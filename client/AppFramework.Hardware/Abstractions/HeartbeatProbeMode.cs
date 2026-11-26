namespace AppFramework.Hardware.Abstractions;

/// <summary>
/// 心跳探测方式（统一心跳服务按此对已连接设备判活）。
/// 具体探测行为由 <see cref="HardwareDeviceBase.OnProbeAliveAsync"/> 实现。
/// </summary>
public enum HeartbeatProbeMode
{
    /// <summary>主动探测（设备提供协议级探活，如 PLC 的 TCP 活性检查）</summary>
    ActiveProbe,

    /// <summary>数据新鲜度判定（持续收流设备按最近收帧时间判活，如采集器）</summary>
    DataFreshness,

    /// <summary>不参与心跳判定（被动接收设备，无空闲期探活手段，如扫码枪）</summary>
    None
}
