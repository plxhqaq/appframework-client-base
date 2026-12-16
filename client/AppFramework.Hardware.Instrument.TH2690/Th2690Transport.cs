using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2690;

public enum Th2690TraceDirection
{
    Transmit,
    Receive
}

public sealed class Th2690TraceEventArgs(
    Th2690TraceDirection direction,
    byte[] data,
    DateTimeOffset timestamp) : EventArgs
{
    public Th2690TraceDirection Direction { get; } = direction;

    public byte[] Data { get; } = data ?? throw new ArgumentNullException(nameof(data));

    public DateTimeOffset Timestamp { get; } = timestamp;
}

/// <summary>
/// TH2690 ASCII SCPI 传输层。串口固定 8N1、无握手并以 LF 结束；LAN 当前采用
/// Raw TCP + LF 候选实现，该承载与回包格式尚未实机确认。单读循环仅按 LF 分帧，
/// 查询串行化，并对超时、EOF、断线、取消和重连代次进行隔离。
/// </summary>
public sealed class Th2690Transport : IDisposable
{
    public const int MaximumFrameLength = 65536;

    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly object _sync = new();
    private readonly TimeSpan _commandTimeout;
    private readonly InstrumentCommandFormatOptions _format;

    private Stream? _stream;
    private SerialPort? _serial;
    private TcpClient? _tcpClient;
    private CancellationTokenSource? _connectionCts;
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;
    private TaskCompletionSource<string>? _pending;
    private string? _lastCommand;
    private int _generation;
    private bool _readerFaulted;
    private int _disposed;

    public event EventHandler<Th2690TraceEventArgs>? Trace;

    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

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

    public Th2690Transport() : this(TimeSpan.FromSeconds(2), null)
    {
    }

    internal Th2690Transport(TimeSpan commandTimeout, InstrumentCommandFormatOptions? format = null)
    {
        if (commandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(commandTimeout));
        }

        _commandTimeout = commandTimeout;
        _format = format ?? new InstrumentCommandFormatOptions { Delimiter = InstrumentCommandDelimiter.Lf };
    }

    /// <summary>测试接缝：注入已连接的双工流，不打开物理串口或 LAN。</summary>
    internal Th2690Transport(Stream attachedStream, TimeSpan? commandTimeout = null, InstrumentCommandFormatOptions? format = null)
        : this(commandTimeout ?? TimeSpan.FromSeconds(2), format)
    {
        ArgumentNullException.ThrowIfNull(attachedStream);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            AttachCore(attachedStream, null, null);
        }
    }

    public async Task OpenAsync(Th2690ConnectionOptions options, CancellationToken cancellationToken = default)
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

        Stream stream;
        SerialPort? serial = null;
        TcpClient? tcpClient = null;
        try
        {
            using CancellationTokenSource openCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            openCts.CancelAfter(options.HandshakeTimeout);

            switch (options.Mode)
            {
                case Th2690ConnectionMode.Com:
                    serial = new SerialPort(
                        options.PortName.Trim(),
                        options.BaudRate,
                        Parity.None,
                        8,
                        StopBits.One)
                    {
                        Encoding = Encoding.ASCII,
                        NewLine = "\n",
                        Handshake = Handshake.None,
                        ReadTimeout = options.CommandTimeoutMs,
                        WriteTimeout = options.CommandTimeoutMs,
                        DtrEnable = false,
                        RtsEnable = false
                    };
                    await Task.Run(serial.Open, CancellationToken.None)
                        .WaitAsync(openCts.Token)
                        .ConfigureAwait(false);
                    stream = serial.BaseStream;
                    break;

                case Th2690ConnectionMode.Lan:
                    tcpClient = new TcpClient { NoDelay = true };
                    await tcpClient.ConnectAsync(options.Host.Trim(), options.Port, openCts.Token)
                        .ConfigureAwait(false);
                    stream = tcpClient.GetStream();
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(options), "Unsupported TH2690 connection mode.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_generation != generation)
                {
                    throw new InvalidOperationException("TH2690 connection changed while opening; retry required.");
                }

                AttachCore(stream, serial, tcpClient);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryDispose(stream: null, serial, tcpClient);
            throw new TimeoutException($"TH2690 connection timeout ({options.HandshakeTimeoutMs} ms).");
        }
        catch
        {
            TryDispose(stream: null, serial, tcpClient);
            throw;
        }
    }

    /// <summary>立即取消读写并释放通道；不等待读任务，支持事件回调内安全重入。</summary>
    public Task CloseAsync()
    {
        Stream? stream;
        SerialPort? serial;
        TcpClient? tcpClient;
        CancellationTokenSource? connectionCts;
        CancellationTokenSource? readerCts;
        Task? readerTask;
        TaskCompletionSource<string>? pending;
        lock (_sync)
        {
            _generation++;
            stream = _stream;
            serial = _serial;
            tcpClient = _tcpClient;
            connectionCts = _connectionCts;
            readerCts = _readerCts;
            readerTask = _readerTask;
            pending = _pending;
            _stream = null;
            _serial = null;
            _tcpClient = null;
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
        TryDispose(tcpClient);
        pending?.TrySetException(new OperationCanceledException("TH2690 connection closed."));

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
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        TaskCompletionSource<string> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource operationCts = CreateOperationCancellation(cancellationToken, out int generation);
        bool entered = false;
        bool abandonConnection = false;
        try
        {
            await _ioGate.WaitAsync(operationCts.Token).ConfigureAwait(false);
            entered = true;
            lock (_sync)
            {
                EnsureCurrentConnection(generation);
                if (_pending is not null)
                {
                    throw new InvalidOperationException("A TH2690 query is already waiting for a response.");
                }

                _pending = waiter;
            }

            try
            {
                await WriteCoreAsync(command, generation, operationCts.Token).ConfigureAwait(false);
            }
            catch
            {
                abandonConnection = true;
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
                abandonConnection = true;
                throw new TimeoutException($"TH2690 response timeout ({timeout.TotalSeconds:0.#} s): {command}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                abandonConnection = true;
                throw;
            }
        }
        finally
        {
            ClearPending(waiter, generation);
            // A late response cannot be correlated after a query is abandoned.
            if (abandonConnection)
            {
                try
                {
                    MarkFaulted(generation, new IOException($"TH2690 query abandoned: {command}"));
                }
                finally
                {
                    await CloseAsync().ConfigureAwait(false);
                }
            }
            if (entered)
            {
                _ioGate.Release();
            }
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

            try
            {
                await WriteCoreAsync(command, generation, operationCts.Token).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    MarkFaulted(generation, new IOException($"TH2690 command write abandoned: {command}"));
                }
                finally
                {
                    await CloseAsync().ConfigureAwait(false);
                }
                throw;
            }
        }
        finally
        {
            if (entered)
            {
                _ioGate.Release();
            }
        }
    }

    /// <summary>断开、异常和释放阶段使用独立有限令牌发送安全命令，不等待查询响应。</summary>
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

            if (stream is null)
            {
                throw new InvalidOperationException("TH2690 connection is closed.");
            }

            byte[] payload = Encoding.ASCII.GetBytes(_format.FormatCommand(command));
            Trace?.Invoke(this, new Th2690TraceEventArgs(Th2690TraceDirection.Transmit, payload, DateTimeOffset.Now));
            using CancellationTokenSource writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            writeCts.CancelAfter(_commandTimeout);
            try
            {
                await stream.WriteAsync(payload, writeCts.Token).AsTask().WaitAsync(writeCts.Token).ConfigureAwait(false);
                await stream.FlushAsync(writeCts.Token).WaitAsync(writeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"TH2690 safety command write timeout: {command}");
            }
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
        if (_generation != generation || _stream is null)
        {
            throw new InvalidOperationException("TH2690 connection is closed.");
        }

        if (Volatile.Read(ref _readerFaulted))
        {
            throw new InvalidOperationException("TH2690 connection is lost.");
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

    private async Task WriteCoreAsync(string command, int generation, CancellationToken cancellationToken)
    {
        Stream stream;
        string commandLine = _format.FormatLine(command);
        lock (_sync)
        {
            EnsureCurrentConnection(generation);
            stream = _stream!;
            _lastCommand = commandLine;
        }

        byte[] payload = Encoding.ASCII.GetBytes(_format.FormatCommand(command));
        Trace?.Invoke(this, new Th2690TraceEventArgs(Th2690TraceDirection.Transmit, payload, DateTimeOffset.Now));
        using CancellationTokenSource writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        writeCts.CancelAfter(_commandTimeout);
        try
        {
            await stream.WriteAsync(payload, writeCts.Token).AsTask().WaitAsync(writeCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(writeCts.Token).WaitAsync(writeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"TH2690 command write timeout ({_commandTimeout.TotalSeconds:0.#} s): {command}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            MarkFaulted(generation, new IOException($"TH2690 command write failed: {command}"));
            throw;
        }
    }

    private void AttachCore(Stream stream, SerialPort? serial, TcpClient? tcpClient)
    {
        CancellationTokenSource connectionCts = new();
        CancellationTokenSource readerCts = new();
        _generation++;
        int generation = _generation;
        _stream = stream;
        _serial = serial;
        _tcpClient = tcpClient;
        _connectionCts = connectionCts;
        _readerCts = readerCts;
        _pending = null;
        _lastCommand = null;
        Volatile.Write(ref _readerFaulted, false);
        _readerTask = Task.Run(
            () => ReadLoopAsync(stream, generation, readerCts.Token, connectionCts),
            CancellationToken.None);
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
                if (read <= 0)
                {
                    throw new EndOfStreamException("TH2690 stream returned EOF.");
                }

                byte[] snapshot = buffer[..read];
                Trace?.Invoke(this, new Th2690TraceEventArgs(Th2690TraceDirection.Receive, snapshot, DateTimeOffset.Now));
                for (int index = 0; index < read; index++)
                {
                    char character = (char)buffer[index];
                    if (character == '\r' || character == '\n')
                    {
                        if (line.Length > 0)
                        {
                            DispatchLine(NormalizeLine(line.ToString()), generation);
                            line.Clear();
                        }
                    }
                    else
                    {
                        line.Append(character);
                        if (line.Length > MaximumFrameLength)
                        {
                            throw new IOException($"TH2690 response frame exceeds {MaximumFrameLength} characters.");
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            MarkFaulted(generation, ex is IOException io ? io : new IOException("TH2690 read failed.", ex));
        }
        finally
        {
            if (token.IsCancellationRequested)
            {
                Cancel(connectionCts);
            }
        }
    }

    private void DispatchLine(string line, int generation)
    {
        if (line.Length == 0)
        {
            return;
        }

        TaskCompletionSource<string>? waiter;
        lock (_sync)
        {
            if (_generation != generation || _stream is null || Volatile.Read(ref _readerFaulted))
            {
                return;
            }

            if (!string.IsNullOrEmpty(_lastCommand)
                && string.Equals(line, _lastCommand, StringComparison.Ordinal))
            {
                return;
            }

            waiter = _pending;
            _pending = null;
        }

        if (waiter is not null)
        {
            waiter.TrySetResult(line);
        }
        else
        {
            DataReceived?.Invoke(this, new InstrumentDataReceivedEventArgs(line, DateTimeOffset.Now));
        }
    }

    private void MarkFaulted(int generation, IOException error)
    {
        TaskCompletionSource<string>? pending;
        CancellationTokenSource? connectionCts;
        lock (_sync)
        {
            if (_generation != generation || _stream is null || Volatile.Read(ref _readerFaulted))
            {
                return;
            }

            Volatile.Write(ref _readerFaulted, true);
            pending = _pending;
            _pending = null;
            connectionCts = _connectionCts;
        }

        pending?.TrySetException(new InvalidOperationException("TH2690 connection lost.", error));
        if (connectionCts is not null)
        {
            Cancel(connectionCts);
        }

        ConnectionLost?.Invoke(this, error);
    }

    private static string NormalizeLine(string line)
        => line.EndsWith('\r') ? line[..^1] : line;

    private static void Cancel(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch
        {
        }
    }

    private static void TryDispose(Stream? stream, SerialPort? serial, TcpClient? tcpClient)
    {
        TryDispose(stream);
        TryDispose(serial);
        TryDispose(tcpClient);
    }

    private static void TryDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch
        {
        }
    }

    /// <summary>测试接缝：替换当前流并推进代次，用于验证旧读循环不会污染新连接。</summary>
    internal Task ReattachAsync(Stream attachedStream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachedStream);
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        CloseAsync();
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            AttachCore(attachedStream, null, null);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            Volatile.Write(ref _disposed, 1);
        }

        _ = CloseAsync();
    }
}
