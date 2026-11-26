using System.Collections.Concurrent;
using System.Text;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

/// <summary>可注入、分片输入的双工流；不依赖真实串口。</summary>
internal sealed class FakeDuplexStream : Stream
{
    private readonly ConcurrentQueue<byte> _reads = new();
    private readonly SemaphoreSlim _readSignal = new(0);
    private readonly object _writeLock = new();
    private readonly List<byte[]> _writes = [];
    private readonly Func<byte[], CancellationToken, Task>? _onWrite;
    private int _completed;

    public FakeDuplexStream(Func<byte[], CancellationToken, Task>? onWrite = null)
    {
        _onWrite = onWrite;
    }

    public IReadOnlyList<byte[]> Writes
    {
        get
        {
            lock (_writeLock) return _writes.ToArray();
        }
    }

    public IEnumerable<string> Commands => Writes.Select(static bytes =>
        Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n'));

    public void Enqueue(string text)
    {
        foreach (byte value in Encoding.ASCII.GetBytes(text)) _reads.Enqueue(value);
        _readSignal.Release(Encoding.ASCII.GetByteCount(text));
    }

    public void CompleteReads()
    {
        if (Interlocked.Exchange(ref _completed, 1) == 0) _readSignal.Release();
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _completed) != 0 && _reads.IsEmpty) throw new EndOfStreamException();
        await _readSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!_reads.TryDequeue(out byte value))
        {
            if (Volatile.Read(ref _completed) != 0) throw new EndOfStreamException();
            throw new IOException("Read signal without data.");
        }
        buffer.Span[0] = value;
        return 1;
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] snapshot = buffer[offset..(offset + count)];
        lock (_writeLock) _writes.Add(snapshot);
        if (_onWrite is not null) await _onWrite(snapshot, cancellationToken).ConfigureAwait(false);
    }

    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) CompleteReads();
        base.Dispose(disposing);
    }
}

internal static class TestAsync
{
    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(2);
        DateTime deadline = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Condition was not met.");
            await Task.Delay(10).ConfigureAwait(false);
        }
    }
}
