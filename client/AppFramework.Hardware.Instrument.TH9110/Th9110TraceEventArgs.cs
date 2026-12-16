namespace AppFramework.Hardware.Instrument.TH9110;

/// <summary>TH9110 原始字节方向。</summary>
public enum Th9110TraceDirection
{
    Transmit,
    Receive
}

/// <summary>TH9110 原始收发事件参数；字节数组为当时收发的独立快照。</summary>
public sealed class Th9110TraceEventArgs(
    Th9110TraceDirection direction,
    byte[] data,
    DateTimeOffset timestamp) : EventArgs
{
    public Th9110TraceDirection Direction { get; } = direction;

    public byte[] Data { get; } = data ?? throw new ArgumentNullException(nameof(data));

    public DateTimeOffset Timestamp { get; } = timestamp;
}
