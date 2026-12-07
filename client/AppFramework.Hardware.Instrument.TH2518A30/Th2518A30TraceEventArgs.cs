namespace AppFramework.Hardware.Instrument.TH2518A30;

/// <summary>TH2518A-30 原始字节方向。</summary>
public enum Th2518A30TraceDirection
{
    Transmit,
    Receive
}

/// <summary>
/// TH2518A-30 原始收发事件参数；字节数组为当时收发的独立快照。
/// 现场排查用：设备层把它转成 [TX]/[RX] 日志，控制台据此显示原始报文。
/// </summary>
public sealed class Th2518A30TraceEventArgs(
    Th2518A30TraceDirection direction,
    byte[] data,
    DateTimeOffset timestamp) : EventArgs
{
    public Th2518A30TraceDirection Direction { get; } = direction;

    public byte[] Data { get; } = data ?? throw new ArgumentNullException(nameof(data));

    public DateTimeOffset Timestamp { get; } = timestamp;
}
