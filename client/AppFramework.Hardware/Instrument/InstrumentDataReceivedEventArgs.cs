namespace AppFramework.Hardware.Instrument;

/// <summary>
/// 仪器主动数据帧事件参数（设备非应答式返回的帧，如测试结束自动返回的结果）。
/// </summary>
public sealed class InstrumentDataReceivedEventArgs : EventArgs
{
    /// <param name="data">数据帧原始文本（已按设备分帧规则切分、去除回显）</param>
    /// <param name="timestamp">接收时间</param>
    public InstrumentDataReceivedEventArgs(string data, DateTimeOffset timestamp)
    {
        Data = data;
        Timestamp = timestamp;
    }

    /// <summary>数据帧原始文本（已按设备分帧规则切分、去除回显）</summary>
    public string Data { get; }

    /// <summary>接收时间</summary>
    public DateTimeOffset Timestamp { get; }
}
