// ============================================================================
//  文件：C2A4Options.cs
//  说明：C2A4 采集卡实例配置选项模型（由 C2A4CollectorPlugin 按 CollectorConfig.Settings
//        解析生成）。一张物理卡 = 一个 CollectorConfig = 6 通道（Analog0-3 / Encoder0-1）+
//        一个网口 + 从站号 + 卡采样率。卡侧仅做满量程直出换算（raw/32767*20），
//        系数/补偿等按通道换算交由框架 IChannelScalingService（工位/换算服务）处理，
//        故本模型不再持有 AnalogChannel/EncoderChannel/各系数/补偿等旧字段。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.C2A4.Models;

/// <summary>C2A4 采集卡实例配置</summary>
public sealed class C2A4Options
{
    /// <summary>模拟量满量程换算基数（raw/32767*20，与老程序一致）</summary>
    private const double FullScaleDivisor = 32767.0;
    private const double FullScaleRange = 20.0;

    /// <summary>采集器名称（注册到采集器管理器的唯一标识）</summary>
    public string Name { get; set; } = "C2A4";

    /// <summary>本卡所选网卡描述串（NetworkInterface.Description；多网卡拼接与全局初始化由协调器统一负责）</summary>
    public string NetworkPorts { get; set; } = string.Empty;

    /// <summary>EtherCAT 从站（采集卡）号，自 1 开始，上限 65535；决定协调器拼接/启动顺序</summary>
    public int SlaveId { get; set; } = 1;

    /// <summary>标称采样率（Hz，范围 1-30000，默认 1000；由协调器统一下发 SetTimerMode）</summary>
    public int SampleRateHz { get; set; } = 1000;

    /// <summary>连接探测超时(ms)：总线就绪后须在此窗口内成功读到一次批量采样才判连接成功</summary>
    public int ConnectProbeTimeoutMs { get; set; } = 3000;

    /// <summary>
    /// 模拟量原始值 → 物理值：仅做满量程直出 <c>raw / 32767 * 20</c>（不含系数/补偿）。
    /// 通道级 Scale/Zero 换算交由框架 <c>IChannelScalingService</c>（缩放层）应用。
    /// </summary>
    /// <param name="raw">原生直出 short 值</param>
    /// <returns>满量程换算后的模拟量物理值</returns>
    public static double ToAnalogPhysical(short raw) => (double)raw / FullScaleDivisor * FullScaleRange;

    /// <summary>
    /// 编码器原始值 → 物理值：编码器为原始计数（不做系数换算）。
    /// </summary>
    /// <param name="raw">编码器计数原始值</param>
    /// <returns>编码器原始计数</returns>
    public static double ToEncoderPhysical(int raw) => raw;
}
