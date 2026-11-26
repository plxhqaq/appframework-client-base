using System.IO.Ports;
using System.Text;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.Keithley2602;

/// <summary>
/// Keithley 2602 直通串口传输层。固定 ASCII + CRLF，单读线程按 CR 或 LF 分帧；
/// 所有命令/查询经 SemaphoreSlim 串行化，写超时与响应超时分别可配置。
/// </summary>
public sealed class Keithley2602Transport : IDisposable
{
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly object _sync = new();
    private readonly TimeSpan _commandTimeout;

    private Stream? _stream;
    private SerialPort? _serial;
    private CancellationTokenSource? _connectionCts;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;
    private TaskCompletionSource<string>? _pending;
    private string? _lastCommand;
    private int _generation;
    private bool _readerFaulted;
    private int _disposed;

    /// <summary>原始发送/接收字节，设备层将其写入硬件日志。</summary>
    public event EventHandler<SerialTraceEventArgs>? Trace;

    /// <summary>非主动关闭导致的断线；可能从读线程触发。</summary>
    public event EventHandler<IOException>? ConnectionLost;

    public bool IsOpen
    {
        get
        {
            lock (_sync)
            {
                return _stream is not null && !Volatile.Read(ref _readerFaulted);
            }
        }
    }

    internal bool CanAttemptSafetyWrite
    {
        get
        {
            lock (_sync)
            {
                return _stream is not null && Volatile.Read(ref _disposed) == 0;
            }
        }
    }

    public Keithley2602Transport() : this(TimeSpan.FromSeconds(2)) { }

    internal Keithley2602Transport(TimeSpan commandTimeout)
    {
        if (commandTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(commandTimeout));
        _commandTimeout = commandTimeout;
    }

    /// <summary>测试接缝：注入已连接的双工流，不打开物理串口。</summary>
    internal Keithley2602Transport(Stream attachedStream, TimeSpan? commandTimeout = null)
        : this(commandTimeout ?? TimeSpan.FromSeconds(2))
    {
        ArgumentNullException.ThrowIfNull(attachedStream);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            AttachCore(attachedStream, null);
        }
    }

    public async Task OpenAsync(Keithley2602ConnectionOptions options, CancellationToken cancellationToken = default)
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

        SerialPort serial = new(options.PortName, options.BaudRate, options.Parity, options.DataBits, options.StopBits)
        {
            Encoding = Encoding.ASCII,
            NewLine = "\r\n",
            Handshake = options.Handshake,
            ReadTimeout = options.CommandTimeoutMs,
            WriteTimeout = options.CommandTimeoutMs,
            DtrEnable = false,
            RtsEnable = false
        };
        try
        {
            // SerialPort.Open 本身没有取消契约；取消令牌在打开后立即检查并关闭。
            await Task.Run(serial.Open, CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_generation != generation) throw new InvalidOperationException("串口连接状态已变更，请重试");
                AttachCore(serial.BaseStream, serial);
            }
        }
        catch
        {
            serial.Dispose();
            throw;
        }
    }

    /// <summary>立即取消读写并释放通道；不等待读任务，支持事件回调内安全重入。</summary>
    public Task CloseAsync()
    {
        Stream? stream;
        SerialPort? serial;
        CancellationTokenSource? connectionCts;
        CancellationTokenSource? readerCts;
        Task? readerTask;
        TaskCompletionSource<string>? pending;
        lock (_sync)
        {
            _generation++;
            stream = _stream;
            serial = _serial;
            connectionCts = _connectionCts;
            readerCts = _readerCts;
            readerTask = _readerTask;
            pending = _pending;
            _stream = null;
            _serial = null;
            _connectionCts = null;
            _readerCts = null;
            _readerTask = null;
            _pending = null;
            _lastCommand = null;
        }

        Cancel(connectionCts);
        Cancel(readerCts);
        TryDispose(stream);
        TryDispose(serial);
        pending?.TrySetException(new InvalidOperationException("仪器连接已关闭"));
        if (readerCts is not null && readerTask is not null)
        {
            _ = readerTask.ContinueWith(
                static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                readerCts,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        else
        {
            readerCts?.Dispose();
        }
        connectionCts?.Dispose();
        return Task.CompletedTask;
    }

    public async Task<string> QueryAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        TaskCompletionSource<string> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource operationCts = CreateOperationCancellation(cancellationToken, out int generation);
        bool entered = false;
        try
        {
            await _ioGate.WaitAsync(operationCts.Token).ConfigureAwait(false);
            entered = true;
            lock (_sync)
            {
                EnsureCurrentConnection(generation);
                if (_pending is not null) throw new InvalidOperationException("已有查询在等待响应");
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

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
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
            if (entered) _ioGate.Release();
        }
    }

    public async Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using CancellationTokenSource operationCts = CreateOperationCancellation(cancellationToken, out int generation);
        bool entered = false;
        try
        {
            await _ioGate.WaitAsync(operationCts.Token).ConfigureAwait(false);
            entered = true;
            lock (_sync)
            {
                EnsureCurrentConnection(generation);
            }
            await WriteCoreAsync(command, generation, operationCts.Token).ConfigureAwait(false);
        }
        finally
        {
            if (entered) _ioGate.Release();
        }
    }

    internal async Task SendSafetyCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Stream? stream;
            lock (_sync)
            {
                stream = _stream;
            }
            if (stream is null) throw new InvalidOperationException("仪器连接已关闭");

            byte[] payload = Encoding.ASCII.GetBytes(command + "\r\n");
            Trace?.Invoke(this, new SerialTraceEventArgs(SerialTraceDirection.Transmit, payload, DateTimeOffset.Now));
            using CancellationTokenSource writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            writeCts.CancelAfter(_commandTimeout);
            await stream.WriteAsync(payload, writeCts.Token).AsTask().WaitAsync(writeCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(writeCts.Token).WaitAsync(writeCts.Token).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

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
        if (_generation != generation || _stream is null) throw new InvalidOperationException("仪器连接已关闭");
        if (Volatile.Read(ref _readerFaulted)) throw new InvalidOperationException("仪器连接已断开");
    }

    private void ClearPending(TaskCompletionSource<string> waiter, int generation)
    {
        lock (_sync)
        {
            if (_generation == generation && ReferenceEquals(_pending, waiter)) _pending = null;
        }
    }

    private async Task WriteCoreAsync(string command, int generation, CancellationToken cancellationToken)
    {
        Stream stream;
        lock (_sync)
        {
            EnsureCurrentConnection(generation);
            stream = _stream!;
            _lastCommand = command;
        }

        byte[] payload = Encoding.ASCII.GetBytes(command + "\r\n");
        Trace?.Invoke(this, new SerialTraceEventArgs(SerialTraceDirection.Transmit, payload, DateTimeOffset.Now));
        using CancellationTokenSource writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        writeCts.CancelAfter(_commandTimeout);
        try
        {
            await stream.WriteAsync(payload, writeCts.Token).AsTask().WaitAsync(writeCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(writeCts.Token).WaitAsync(writeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"仪器命令写入超时（{_commandTimeout.TotalSeconds:0.#}s）：{command}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            MarkFaulted(generation, new IOException($"仪器命令写入失败：{command}"));
            throw;
        }
    }

    private void AttachCore(Stream stream, SerialPort? serial)
    {
        CancellationTokenSource connectionCts = new();
        CancellationTokenSource readerCts = new();
        _generation++;
        int generation = _generation;
        _stream = stream;
        _serial = serial;
        _connectionCts = connectionCts;
        _readerCts = readerCts;
        _pending = null;
        _lastCommand = null;
        Volatile.Write(ref _readerFaulted, false);
        _readerTask = Task.Run(() => ReadLoopAsync(stream, generation, readerCts.Token, connectionCts), CancellationToken.None);
    }

    private async Task ReadLoopAsync(Stream stream, int generation, CancellationToken token, CancellationTokenSource connectionCts)
    {
        byte[] buffer = new byte[512];
        StringBuilder line = new();
        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (read <= 0) throw new EndOfStreamException("串口返回 EOF");
                byte[] snapshot = buffer[..read];
                Trace?.Invoke(this, new SerialTraceEventArgs(SerialTraceDirection.Receive, snapshot, DateTimeOffset.Now));
                for (int i = 0; i < read; i++)
                {
                    char c = (char)buffer[i];
                    if (c is '\r' or '\n')
                    {
                        DispatchLine(line.ToString(), generation);
                        line.Clear();
                    }
                    else
                    {
                        line.Append(c);
                        if (line.Length > 65536) throw new IOException("仪器响应行超过 65536 字符");
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            MarkFaulted(generation, ex is IOException io ? io : new IOException("串口读取失败", ex));
        }
        finally
        {
            if (token.IsCancellationRequested) Cancel(connectionCts);
        }
    }

    private void DispatchLine(string line, int generation)
    {
        if (line.Length == 0) return;
        TaskCompletionSource<string>? waiter;
        lock (_sync)
        {
            if (_generation != generation || _stream is null || Volatile.Read(ref _readerFaulted)) return;
            if (!string.IsNullOrEmpty(_lastCommand)
                && line.Trim().Equals(_lastCommand.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            waiter = _pending;
            _pending = null;
        }

        if (waiter is not null) waiter.TrySetResult(line);
        else DataReceived?.Invoke(this, new InstrumentDataReceivedEventArgs(line, DateTimeOffset.Now));
    }

    /// <summary>无查询等待时的主动响应帧。</summary>
    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    private void MarkFaulted(int generation, IOException error)
    {
        TaskCompletionSource<string>? pending;
        CancellationTokenSource? connectionCts;
        lock (_sync)
        {
            if (_generation != generation || _stream is null || Volatile.Read(ref _readerFaulted)) return;
            Volatile.Write(ref _readerFaulted, true);
            pending = _pending;
            _pending = null;
            connectionCts = _connectionCts;
        }
        pending?.TrySetException(new InvalidOperationException("仪器连接已断开", error));
        if (connectionCts is not null) Cancel(connectionCts);
        ConnectionLost?.Invoke(this, error);
    }

    private static void Cancel(CancellationTokenSource? cts)
    {
        try { cts?.Cancel(); } catch { }
    }

    private static void TryDispose(IDisposable? disposable)
    {
        try { disposable?.Dispose(); } catch { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Volatile.Write(ref _disposed, 1);
        }
        CloseAsync().GetAwaiter().GetResult();
        // 不释放 _ioGate：已进入的 finally 仍需 Release。
    }
}
