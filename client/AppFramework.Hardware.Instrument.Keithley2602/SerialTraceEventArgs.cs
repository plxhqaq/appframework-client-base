namespace AppFramework.Hardware.Instrument.Keithley2602;

/// <summary>串口原始字节方向。</summary>
public enum SerialTraceDirection
{
    Transmit,
    Receive
}

/// <summary>串口原始收发事件参数；字节数组为当时收发的独立快照。</summary>
public sealed class SerialTraceEventArgs(
    SerialTraceDirection direction,
    byte[] data,
    DateTimeOffset timestamp) : EventArgs
{
    public SerialTraceDirection Direction { get; } = direction;
    public byte[] Data { get; } = data ?? throw new ArgumentNullException(nameof(data));
    public DateTimeOffset Timestamp { get; } = timestamp;
}
