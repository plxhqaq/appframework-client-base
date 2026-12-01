using System.Diagnostics;

namespace AppFramework.Hardware.Android.Tests;

internal sealed record AdbTransportCall(
    IReadOnlyList<string> Arguments,
    TimeSpan Timeout,
    long StartedAtTimestamp);

/// <summary>不启动任何进程的可编程 ADB 传输假实现。</summary>
internal sealed class FakeAdbCommandTransport : IAdbCommandTransport
{
    private readonly object _sync = new();
    private readonly List<AdbTransportCall> _calls = [];
    private readonly Func<long> _timestampProvider;
    private int _active;
    private int _maxActive;
    private int _disposeCount;

    public FakeAdbCommandTransport(string devicesOutput, Func<long>? timestampProvider = null)
    {
        DevicesOutput = devicesOutput;
        _timestampProvider = timestampProvider ?? Stopwatch.GetTimestamp;
    }

    public string DevicesOutput { get; set; }

    public Func<IReadOnlyList<string>, TimeSpan, CancellationToken, Task<AdbCommandResult>>? Handler { get; set; }

    public IReadOnlyList<AdbTransportCall> Calls
    {
        get
        {
            lock (_sync)
            {
                return _calls.ToArray();
            }
        }
    }

    public int MaxActive
    {
        get
        {
            lock (_sync)
            {
                return _maxActive;
            }
        }
    }

    public int DisposeCount
    {
        get
        {
            lock (_sync)
            {
                return _disposeCount;
            }
        }
    }

    public async Task<AdbCommandResult> ExecuteAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeCount) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        string[] snapshot = arguments.ToArray();
        lock (_sync)
        {
            _calls.Add(new AdbTransportCall(snapshot, timeout, _timestampProvider()));
            _active++;
            _maxActive = Math.Max(_maxActive, _active);
        }

        try
        {
            if (Handler is not null)
            {
                return await Handler(snapshot, timeout, cancellationToken);
            }

            bool isDeviceListing = snapshot.SequenceEqual(new[] { "devices", "-l" }, StringComparer.Ordinal);
            return new AdbCommandResult(0, isDeviceListing ? DevicesOutput : "OK", string.Empty);
        }
        finally
        {
            lock (_sync)
            {
                _active--;
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposeCount++;
        }
    }
}
