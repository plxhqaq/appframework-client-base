// ============================================================================
//  文件：Th9110Transport.cs
//  说明：TH9110 传输层（纯 BCL，WPF-free）。双传输模式（RS232 串口 / TCP 透传），
//        统一实现串口协议的三件套：
//        1) 命令以 ASCII + NL 结束符下发（仪表收到 NL 开始执行）；
//        2) 回显过滤（行前缀匹配自适应）——现场仪表可能未开「字符回显」：
//           旧实现按「命令字符数 + 1」固定吞字符，会把响应开头吃掉（实机日志：
//           *IDN? 只剩半截、TRGMODE? 短响应整行被吞致连接超时）。现改为对
//           NL 分帧后的整行做前缀匹配：行以最近下发的命令文本开头即视为回显
//           剥离——剥空整行丢弃（回显带 NL），有残尾则残尾作响应（回显不带 NL
//           的粘连变体），无回显时不命中、响应原样交付；
//        3) 单查询等待槽 + 主动帧事件：有查询在等时数据行交给查询方，
//           否则以 DataReceived 事件上报（测试结束自动返回的结果帧走此路径）。
//        命令写入经信号量串行化；响应超时抛 TimeoutException（超时后到达的
//        数据行自动转为 DataReceived，不丢失）。
//        internal 测试接缝：可注入已连接的 Stream 做协议级单元测试。
// ============================================================================

using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH9110;

/// <summary>
/// TH9110 传输层。支持串口（Com）与 TCP 透传（Tcp）两种模式，
/// 对外提供查询/下发/主动帧事件三个能力。
/// </summary>
public sealed class Th9110Transport : IDisposable
{
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _sync = new();
    private readonly InstrumentCommandFormatOptions _format;

    private Stream? _stream;
    private SerialPort? _serial;
    private TcpClient? _tcp;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;

    /// <summary>当前查询等待槽（单条命令串行化下至多一个）</summary>
    private TaskCompletionSource<string>? _pending;

    /// <summary>最近下发的命令文本（回显行前缀匹配用；写侧置、读侧取，经 Volatile；
    /// 查询完成后仍粘住，保证超时后才到达的回显行仍被丢弃）</summary>
    private string? _lastCommand;

    /// <summary>当前行累积缓冲</summary>
    private readonly StringBuilder _line = new();

    /// <summary>读线程故障标记（跨线程访问一律经 Volatile）</summary>
    private bool _readerFaulted;
    private int _disposed;

    /// <summary>收到设备主动返回的数据帧（非查询响应）时触发；可能任意线程</summary>
    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    /// <summary>原始收发字节事件（设备层转 [TX]/[RX] 日志）；可能任意线程</summary>
    public event EventHandler<Th9110TraceEventArgs>? Trace;

    /// <summary>是否处于已打开状态</summary>
    public bool IsOpen => Volatile.Read(ref _readerFaulted) == false && _stream is not null;

    public Th9110Transport(InstrumentCommandFormatOptions? format = null)
    {
        _format = format ?? new InstrumentCommandFormatOptions { Delimiter = InstrumentCommandDelimiter.Lf };
    }

    /// <summary>测试接缝：注入已连接的双工流（不建立物理连接）</summary>
    internal Th9110Transport(Stream attachedStream, InstrumentCommandFormatOptions? format = null)
    {
        ArgumentNullException.ThrowIfNull(attachedStream);
        _format = format ?? new InstrumentCommandFormatOptions { Delimiter = InstrumentCommandDelimiter.Lf };
        Attach(attachedStream);
    }

    /// <summary>按连接参数打开通道（先关闭既有连接，支持重连复用）</summary>
    /// <param name="options">连接参数</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task OpenAsync(Th9110ConnectionOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await CloseAsync().ConfigureAwait(false);

        if (options.Mode == Th9110TransportMode.Tcp)
        {
            TcpClient tcp = new();
            try
            {
                using CancellationTokenSource connectCts =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(options.ConnectTimeout);
                await tcp.ConnectAsync(options.IpAddress, options.TcpPort, connectCts.Token).ConfigureAwait(false);
                tcp.NoDelay = true;
            }
            catch (Exception)
            {
                tcp.Dispose();
                throw;
            }
            lock (_sync)
            {
                _tcp = tcp;
            }
            Attach(tcp.GetStream());
        }
        else
        {
            SerialPort serial = new(options.PortName, options.BaudRate, options.Parity, options.DataBits, options.StopBits)
            {
                NewLine = "\n",
                Handshake = options.Handshake,
                DtrEnable = true,
                RtsEnable = true,
                ReadTimeout = 1000,
                WriteTimeout = 1000
            };
            serial.Open();
            lock (_sync)
            {
                _serial = serial;
            }
            Attach(serial.BaseStream);
        }
    }

    /// <summary>关闭通道（幂等；取消读线程并释放串口/Socket）</summary>
    public async Task CloseAsync()
    {
        Stream? stream;
        SerialPort? serial;
        TcpClient? tcp;
        CancellationTokenSource? readerCts;
        Task? readerTask;
        lock (_sync)
        {
            stream = _stream;
            serial = _serial;
            tcp = _tcp;
            readerCts = _readerCts;
            readerTask = _readerTask;
            _stream = null;
            _serial = null;
            _tcp = null;
            _readerCts = null;
            _readerTask = null;
            _line.Clear();
        }

        try
        {
            readerCts?.Cancel();
        }
        catch
        {
            // 取消异常忽略（关闭路径尽力而为）
        }

        try
        {
            stream?.Dispose();
        }
        catch
        {
        }
        try
        {
            serial?.Dispose();
        }
        catch
        {
        }
        try
        {
            tcp?.Dispose();
        }
        catch
        {
        }

        if (readerTask is not null)
        {
            try
            {
                await readerTask.ConfigureAwait(false);
            }
            catch
            {
                // 读线程收尾异常忽略
            }
        }

        readerCts?.Dispose();
        FailPending(new InvalidOperationException("仪器连接已关闭"));
    }

    /// <summary>
    /// 发送命令并等待一条响应行（跳过命令回显；NL 分帧）。
    /// 未连接抛 InvalidOperationException；超时抛 TimeoutException。
    /// </summary>
    /// <param name="command">命令文本（不含结束符）</param>
    /// <param name="timeout">响应超时</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task<string> QueryAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        TaskCompletionSource<string> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfNotOpen();
            lock (_sync)
            {
                if (_pending is not null)
                {
                    throw new InvalidOperationException("已有查询在等待响应");
                }
                _pending = waiter;
            }

            try
            {
                await WriteCoreAsync(command, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (_sync)
                {
                    _pending = null;
                }
                throw;
            }

            using CancellationTokenSource timeoutCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            try
            {
                string response = await waiter.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                return response;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"仪器响应超时（{timeout.TotalSeconds:0.#}s）：{command}");
            }
        }
        finally
        {
            lock (_sync)
            {
                _pending = null;
            }
            _writeGate.Release();
        }
    }

    /// <summary>发送命令不等待响应（仅跳过命令回显）</summary>
    /// <param name="command">命令文本（不含结束符）</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfNotOpen();
            await WriteCoreAsync(command, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>写入命令 + NL 结束符；写前置位回显跳过计数（命令字符 + 结束符）</summary>
    private async Task WriteCoreAsync(string command, CancellationToken cancellationToken)
    {
        Stream stream = _stream ?? throw new InvalidOperationException("仪器未连接");
        if (Volatile.Read(ref _readerFaulted))
        {
            throw new InvalidOperationException("仪器连接已断开");
        }

        // 登记回显匹配命令（行前缀匹配）：必须先于写入，否则回显行可能先于登记到达
        string commandLine = _format.FormatLine(command);
        string wireCommand = _format.FormatCommand(command);
        Volatile.Write(ref _lastCommand, commandLine);
        try
        {
            byte[] payload = Encoding.ASCII.GetBytes(wireCommand);
            Trace?.Invoke(this, new Th9110TraceEventArgs(Th9110TraceDirection.Transmit, payload, DateTimeOffset.Now));
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // 写入失败：清回显匹配命令，避免旧命令误剥后续无关行
            Volatile.Write(ref _lastCommand, null);
            throw;
        }
    }

    /// <summary>附加已打开的流并启动读线程</summary>
    private void Attach(Stream stream)
    {
        CancellationTokenSource readerCts = new();
        lock (_sync)
        {
            _stream = stream;
            _readerCts = readerCts;
            _line.Clear();
            Volatile.Write(ref _lastCommand, null);
        }
        Volatile.Write(ref _readerFaulted, false);
        _readerTask = Task.Run(() => ReadLoopAsync(stream, readerCts.Token), CancellationToken.None);
    }

    /// <summary>读线程：字节 → 回显跳过 → NL 分帧 → 行分发</summary>
    private async Task ReadLoopAsync(Stream stream, CancellationToken token)
    {
        byte[] buffer = new byte[512];
        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break; // 对端关闭
                }
                for (int i = 0; i < read; i++)
                {
                    process(buffer[i]);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return; // 主动关闭
        }
        catch (Exception)
        {
            // 流故障（拔线/对端重置）：标记断开，等待重连
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                Volatile.Write(ref _readerFaulted, true);
                FailPending(new InvalidOperationException("仪器连接已断开"));
            }
        }

        // 局部函数：单字符协议处理（CR/LF 均可分帧 / 累积；回显在整行级剥离）
        void process(byte b)
        {
            char c = (char)b;
            // 默认 LF 协议下响应夹带的 CR 是噪声（行仍以 LF 结束）
            if (c == '\r' && _format.Delimiter == InstrumentCommandDelimiter.Lf)
            {
                return;
            }
            if (c == '\r' || c == '\n')
            {
                string line;
                lock (_sync)
                {
                    line = _line.ToString();
                    _line.Clear();
                }
                if (line.Length > 0)
                {
                    DispatchLine(line);
                }
                return;
            }
            lock (_sync)
            {
                _line.Append(c);
            }
        }
    }

    /// <summary>行分发：先做回显前缀过滤，查询等待者优先，否则以主动帧事件上报</summary>
    private void DispatchLine(string line)
    {
        Trace?.Invoke(this, new Th9110TraceEventArgs(
            Th9110TraceDirection.Receive, Encoding.ASCII.GetBytes(line), DateTimeOffset.Now));

        string? content = StripEchoPrefix(line);
        if (content is null)
        {
            return; // 整行为命令回显，丢弃
        }
        line = content;

        TaskCompletionSource<string>? waiter;
        lock (_sync)
        {
            waiter = _pending;
            _pending = null;
        }

        if (waiter is not null)
        {
            waiter.TrySetResult(line);
            return;
        }

        if (line.Length == 0)
        {
            return;
        }
        DataReceived?.Invoke(this, new InstrumentDataReceivedEventArgs(line, DateTimeOffset.Now));
    }

    /// <summary>
    /// 回显前缀剥离（G4-TH9110）：行以最近命令文本开头（忽略大小写）则视为回显，
    /// 返回剥掉的残尾；残尾为空返回 null（整行回显丢弃）；不匹配则原样返回——
    /// 仪表未开回显时不命中，响应不再被吞。
    /// </summary>
    private string? StripEchoPrefix(string line)
    {
        string? command = Volatile.Read(ref _lastCommand);
        if (string.IsNullOrEmpty(command) || line.Length < command.Length
            || !line.StartsWith(command, StringComparison.OrdinalIgnoreCase))
        {
            return line;
        }

        string rest = line[command.Length..];
        return rest.Length == 0 ? null : rest;
    }

    /// <summary>失败当前查询等待者（断开/关闭时）</summary>
    private void FailPending(Exception exception)
    {
        TaskCompletionSource<string>? waiter;
        lock (_sync)
        {
            waiter = _pending;
            _pending = null;
        }
        waiter?.TrySetException(exception);
    }

    private void ThrowIfNotOpen()
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("仪器未连接");
        }
        if (Volatile.Read(ref _readerFaulted))
        {
            throw new InvalidOperationException("仪器连接已断开");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            CloseAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // 释放路径尽力而为
        }
        _writeGate.Dispose();
    }
}
