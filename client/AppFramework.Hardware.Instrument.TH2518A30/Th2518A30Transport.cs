// ============================================================================
//  文件：Th2518A30Transport.cs
//  说明：TH2518A-30 TCP SCPI 传输层（纯 BCL，WPF-free）。
//        1) 命令以 ASCII + NL 结束符下发；
//        2) 回显仅在整行与最近命令完全相等（忽略大小写）时剥离；
//        3) 单查询等待槽 + 主动帧事件（无查询等待时经 DataReceived 上报）；
//        4) 写入串行化，响应超时抛 TimeoutException；
//        5) 关闭取消整条连接的操作，但不等待读任务，支持回调内重入关闭。
//        internal 测试接缝：可注入已连接的 Stream 做协议级单元测试。
// ============================================================================

using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2518A30;

/// <summary>
/// TH2518A-30 TCP SCPI 传输层，提供查询、下发和主动帧事件能力。
/// </summary>
public sealed class Th2518A30Transport : IDisposable
{
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _sync = new();

    private Stream? _stream;
    private TcpClient? _tcp;
    private SerialPort? _serial;
    private readonly InstrumentCommandFormatOptions _format;
    private CancellationTokenSource? _connectionCts;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;

    /// <summary>当前查询等待槽（单条命令串行化下至多一个）</summary>
    private TaskCompletionSource<string>? _pending;

    /// <summary>最近下发的命令文本（整行回显匹配用）</summary>
    private string? _lastCommand;

    /// <summary>每次 Open/Close 都会递增，用于隔离旧连接的操作与读任务。</summary>
    private int _generation;

    /// <summary>读线程故障标记（跨线程访问一律经 Volatile）</summary>
    private bool _readerFaulted;
    private int _disposed;

    /// <summary>收到设备主动返回的数据帧（非查询响应）时触发；可能任意线程</summary>
    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    /// <summary>原始收发报文事件（现场排查用；设备层转成 [TX]/[RX] 日志）。</summary>
    public event EventHandler<Th2518A30TraceEventArgs>? Trace;

    /// <summary>是否处于已打开状态</summary>
    public bool IsOpen
    {
        get
        {
            lock (_sync)
            {
                return !Volatile.Read(ref _readerFaulted) && _stream is not null;
            }
        }
    }

    public Th2518A30Transport()
        : this(new InstrumentCommandFormatOptions { Delimiter = InstrumentCommandDelimiter.Lf })
    {
    }

    public Th2518A30Transport(InstrumentCommandFormatOptions format)
    {
        _format = format ?? throw new ArgumentNullException(nameof(format));
    }

    /// <summary>测试接缝：注入已连接的双工流（不建立物理连接）</summary>
    internal Th2518A30Transport(Stream attachedStream, InstrumentCommandFormatOptions? format = null)
    {
        ArgumentNullException.ThrowIfNull(attachedStream);
        _format = format ?? new InstrumentCommandFormatOptions { Delimiter = InstrumentCommandDelimiter.Lf };
        lock (_sync)
        {
            AttachCore(attachedStream, null, null);
        }
    }

    /// <summary>按串口或 TCP 参数打开通道（先关闭既有连接，支持重连复用）</summary>
    public async Task OpenAsync(Th2518A30ConnectionOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await CloseAsync().ConfigureAwait(false);

        int generation;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            generation = _generation;
        }

        if (options.Mode == Th2518A30ConnectionMode.Com)
        {
            SerialPort serial = new(options.PortName.Trim(), options.BaudRate, options.Parity, options.DataBits, options.StopBits)
            {
                Handshake = Handshake.None,
                ReadTimeout = SerialPort.InfiniteTimeout,
                WriteTimeout = options.ResponseTimeoutMs,
                DtrEnable = false,
                RtsEnable = false
            };
            try
            {
                using CancellationTokenSource connectCts =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(TimeSpan.FromMilliseconds(options.ConnectTimeoutMs));
                await Task.Run(serial.Open, connectCts.Token).ConfigureAwait(false);
                Stream serialStream = serial.BaseStream;
                lock (_sync)
                {
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                    if (_generation != generation)
                    {
                        throw new InvalidOperationException("仪器连接状态已变更，请重试打开");
                    }
                    AttachCore(serialStream, null, serial);
                }
            }
            catch
            {
                serial.Dispose();
                throw;
            }
            return;
        }

        TcpClient tcp = new();
        try
        {
            using CancellationTokenSource connectCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(TimeSpan.FromMilliseconds(options.ConnectTimeoutMs));
            await tcp.ConnectAsync(options.IpAddress, options.TcpPort, connectCts.Token).ConfigureAwait(false);
            tcp.NoDelay = true;

            Stream stream = tcp.GetStream();
            lock (_sync)
            {
                // Dispose 可能发生在 ConnectAsync 等待期间；此时不得附加新连接。
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_generation != generation)
                {
                    throw new InvalidOperationException("仪器连接状态已变更，请重试打开");
                }
                AttachCore(stream, tcp, null);
            }
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>关闭通道（幂等；立即取消操作并释放流/Socket，不等待读任务）</summary>
    public Task CloseAsync()
    {
        Stream? stream;
        TcpClient? tcp;
        SerialPort? serial;
        CancellationTokenSource? connectionCts;
        CancellationTokenSource? readerCts;
        Task? readerTask;
        TaskCompletionSource<string>? pending;
        lock (_sync)
        {
            _generation++;
            stream = _stream;
            tcp = _tcp;
            serial = _serial;
            connectionCts = _connectionCts;
            readerCts = _readerCts;
            readerTask = _readerTask;
            pending = _pending;
            _stream = null;
            _tcp = null;
            _serial = null;
            _connectionCts = null;
            _readerCts = null;
            _readerTask = null;
            _pending = null;
            _lastCommand = null;
        }

        Cancel(connectionCts);
        Cancel(readerCts);

        try
        {
            stream?.Dispose();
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
        try
        {
            serial?.Dispose();
        }
        catch
        {
        }
        connectionCts?.Dispose();

        if (readerCts is not null && readerTask is not null)
        {
            // 读任务退出后再释放其 CTS；CloseAsync 本身绝不等待该任务。
            _ = readerTask.ContinueWith(
                static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                readerCts,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        pending?.TrySetException(new InvalidOperationException("仪器连接已关闭"));
        return Task.CompletedTask;
    }

    /// <summary>
    /// 发送命令并等待一条响应行（跳过整行命令回显；NL 分帧）。
    /// 未连接抛 InvalidOperationException；超时抛 TimeoutException。
    /// </summary>
    public async Task<string> QueryAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        TaskCompletionSource<string> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource operationCts = CreateOperationCancellation(cancellationToken, out int generation);
        bool gateEntered = false;
        try
        {
            await _writeGate.WaitAsync(operationCts.Token).ConfigureAwait(false);
            gateEntered = true;

            lock (_sync)
            {
                EnsureCurrentConnection(generation);
                if (_pending is not null)
                {
                    throw new InvalidOperationException("已有查询在等待响应");
                }
                _pending = waiter;
            }

            try
            {
                await WriteCoreAsync(command, generation, operationCts.Token).ConfigureAwait(false);
            }
            catch
            {
                ClearPending(waiter, generation);
                throw;
            }

            using CancellationTokenSource timeoutCts =
                CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
            timeoutCts.CancelAfter(timeout);
            try
            {
                return await waiter.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!operationCts.IsCancellationRequested)
            {
                throw new TimeoutException($"仪器响应超时（{timeout.TotalSeconds:0.#}s）：{command}");
            }
        }
        finally
        {
            ClearPending(waiter, generation);
            if (gateEntered)
            {
                _writeGate.Release();
            }
        }
    }

    /// <summary>发送命令不等待响应（后续回显由读线程过滤）</summary>
    public async Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        using CancellationTokenSource operationCts = CreateOperationCancellation(cancellationToken, out int generation);
        bool gateEntered = false;
        try
        {
            await _writeGate.WaitAsync(operationCts.Token).ConfigureAwait(false);
            gateEntered = true;
            lock (_sync)
            {
                EnsureCurrentConnection(generation);
            }
            await WriteCoreAsync(command, generation, operationCts.Token).ConfigureAwait(false);
        }
        finally
        {
            if (gateEntered)
            {
                _writeGate.Release();
            }
        }
    }

    /// <summary>在锁内建立调用方令牌与连接令牌的链接，避免关闭时释放源 CTS 的竞态。</summary>
    private CancellationTokenSource CreateOperationCancellation(CancellationToken cancellationToken, out int generation)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            EnsureCurrentConnection(_generation);
            generation = _generation;
            return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _connectionCts!.Token);
        }
    }

    private void EnsureCurrentConnection(int generation)
    {
        if (_generation != generation || _stream is null)
        {
            throw new InvalidOperationException("仪器连接已关闭");
        }
        if (Volatile.Read(ref _readerFaulted))
        {
            throw new InvalidOperationException("仪器连接已断开");
        }
    }

    private void ClearPending(TaskCompletionSource<string> waiter, int generation)
    {
        lock (_sync)
        {
            if (_generation == generation && ReferenceEquals(_pending, waiter))
            {
                _pending = null;
            }
        }
    }

    /// <summary>写入 ASCII 命令 + NL 结束符</summary>
    private async Task WriteCoreAsync(string command, int generation, CancellationToken cancellationToken)
    {
        Stream stream;
        string commandLine = _format.FormatLine(command);
        string wireCommand = _format.FormatCommand(command);
        lock (_sync)
        {
            EnsureCurrentConnection(generation);
            stream = _stream!;
            _lastCommand = commandLine;
        }

        try
        {
            byte[] payload = Encoding.ASCII.GetBytes(wireCommand);
            Trace?.Invoke(this, new Th2518A30TraceEventArgs(Th2518A30TraceDirection.Transmit, payload, DateTimeOffset.Now));
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lock (_sync)
            {
                if (_generation == generation)
                {
                    _lastCommand = null;
                }
            }
            throw;
        }
    }

    /// <summary>在 _sync 锁内附加已打开的流并启动读任务。</summary>
    private void AttachCore(Stream stream, TcpClient? tcp, SerialPort? serial)
    {
        CancellationTokenSource connectionCts = new();
        CancellationTokenSource readerCts = new();
        _generation++;
        int generation = _generation;
        _stream = stream;
        _tcp = tcp;
        _serial = serial;
        _connectionCts = connectionCts;
        _readerCts = readerCts;
        _pending = null;
        _lastCommand = null;
        Volatile.Write(ref _readerFaulted, false);

        try
        {
            _readerTask = Task.Run(
                () => ReadLoopAsync(stream, readerCts.Token, connectionCts, generation),
                CancellationToken.None);
        }
        catch
        {
            _stream = null;
            _tcp = null;
            _serial = null;
            _connectionCts = null;
            _readerCts = null;
            _readerTask = null;
            connectionCts.Dispose();
            readerCts.Dispose();
            throw;
        }
    }

    /// <summary>读线程：字节 → 回显过滤 → NL 分帧 → 行分发</summary>
    private async Task ReadLoopAsync(
        Stream stream,
        CancellationToken token,
        CancellationTokenSource connectionCts,
        int generation)
    {
        byte[] buffer = new byte[512];
        StringBuilder line = new();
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
                    char c = (char)buffer[i];
                    if (c == '\r' || c == '\n')
                    {
                        if (line.Length > 0)
                        {
                            DispatchLine(line.ToString(), generation);
                            line.Clear();
                        }
                        continue;
                    }
                    line.Append(c);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return; // 主动关闭
        }
        catch (Exception)
        {
            // 流故障（拔线/对端重置）：标记断开，等待重连。
        }
        finally
        {
            TaskCompletionSource<string>? pending = null;
            bool cancelConnection = false;
            lock (_sync)
            {
                if (!token.IsCancellationRequested && _generation == generation)
                {
                    Volatile.Write(ref _readerFaulted, true);
                    pending = _pending;
                    _pending = null;
                    cancelConnection = true;
                }
            }
            pending?.TrySetException(new InvalidOperationException("仪器连接已断开"));
            if (cancelConnection)
            {
                Cancel(connectionCts);
            }
        }
    }

    /// <summary>行分发：整行回显优先过滤；存在等待查询时完成查询，否则作为主动帧上报。</summary>
    private void DispatchLine(string line, int generation)
    {
        Trace?.Invoke(this, new Th2518A30TraceEventArgs(
            Th2518A30TraceDirection.Receive, Encoding.ASCII.GetBytes(line), DateTimeOffset.Now));

        string? content;
        lock (_sync)
        {
            if (_generation != generation || _stream is null)
            {
                return;
            }
            content = StripEcho(line);
        }
        if (content is null)
        {
            return;
        }

        TaskCompletionSource<string>? waiter;
        lock (_sync)
        {
            if (_generation != generation || _stream is null)
            {
                return;
            }
            waiter = _pending;
            _pending = null;
        }

        if (waiter is not null)
        {
            waiter.TrySetResult(line);
            return;
        }

        if (line.Length > 0)
        {
            DataReceived?.Invoke(this, new InstrumentDataReceivedEventArgs(line, DateTimeOffset.Now));
        }
    }

    /// <summary>仅当整行与最近命令完全相等（忽略大小写及首尾空白）时视为回显。</summary>
    private string? StripEcho(string line)
    {
        string? command = _lastCommand;
        return !string.IsNullOrEmpty(command)
            && line.Trim().Equals(command.Trim(), StringComparison.OrdinalIgnoreCase)
                ? null
                : line;
    }

    private static void Cancel(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch
        {
            // 取消异常忽略（关闭路径尽力而为）。
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }
            // 与 OpenAsync 的“检查 disposed + Attach”共用锁，确保不会在销毁后附加连接。
            Volatile.Write(ref _disposed, 1);
        }

        try
        {
            CloseAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // 释放路径尽力而为。
        }

        // 不释放 _writeGate：已进入的 finally 仍需 Release；且从未使用 AvailableWaitHandle，无非托管资源。
    }
}
