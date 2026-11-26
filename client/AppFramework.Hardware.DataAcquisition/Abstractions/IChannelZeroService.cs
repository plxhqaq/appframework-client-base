// ============================================================================
//  文件：IChannelZeroService.cs
//  说明：通道清零服务契约。统一处理「硬件清零 → 不支持时回退软件清零」的
//        业务规则（对齐旧程序调试页清零行为），软件清零值持久化于
//        SoftwareZeroSettings 配置（工位名 + 通道 Id 维度，逐通道独立）。
//        配置写入后由调用方（设备调试页）调用编排刷新运行时换算表。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>通道清零结果类型</summary>
    public enum ChannelZeroOutcome
    {
        /// <summary>硬件清零已执行（软件清零值已归零）</summary>
        HardwareZeroed,

        /// <summary>通道不支持硬件清零，已回退软件清零（补偿当前显示值，使显示归零）</summary>
        SoftwareFallback,

        /// <summary>自动清零：已按当前显示值补偿软件清零值（使显示归零）</summary>
        SoftwareAutoZeroed,

        /// <summary>软件清零值已按要求写入</summary>
        SoftwareWritten,

        /// <summary>采集器未运行/未连接（仅提示，不写入配置）</summary>
        NotConnected,

        /// <summary>失败（工位绑定无效 / 无实时数据 / 执行异常，详见 Message）</summary>
        Failed
    }

    /// <summary>通道清零结果（<paramref name="SoftwareZeroValue"/> 为操作后最新的软件清零值）</summary>
    public sealed record ChannelZeroResult(ChannelZeroOutcome Outcome, double SoftwareZeroValue, string? Message);

    /// <summary>
    /// 通道清零服务：请求硬件清零，不支持时回退软件清零（写入补偿值使显示归零）；
    /// 也支持自动清零（直接读当前显示值补偿归零）与按给定值直接写入软件清零值。
    /// 采集器未运行时仅返回 <see cref="ChannelZeroOutcome.NotConnected"/>，不写入配置、不抛异常。
    /// </summary>
    public interface IChannelZeroService
    {
        /// <summary>
        /// 请求清零指定工位通道：采集器支持硬件清零则执行硬件清零（软件清零值写 0）；
        /// 不支持则读取当前显示值（已换算）计算补偿值（新值 = 旧值 - 显示值）并持久化。
        /// </summary>
        /// <param name="stationName">工位名称</param>
        /// <param name="channelId">通道 Id</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ChannelZeroResult> RequestZeroAsync(string stationName, string channelId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 自动清零指定工位通道：读取当前显示值（已换算）并持久化补偿值（新值 = 旧值 - 显示值），使显示归零；
        /// 不尝试硬件清零（设备侧数据保持不变，仅软件侧抹平读数）。
        /// </summary>
        /// <param name="stationName">工位名称</param>
        /// <param name="channelId">通道 Id</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ChannelZeroResult> RequestAutoZeroAsync(string stationName, string channelId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 将指定工位通道的软件清零值设置为给定值（采集器未运行时仅返回未连接提示）。
        /// </summary>
        /// <param name="stationName">工位名称</param>
        /// <param name="channelId">通道 Id</param>
        /// <param name="value">软件清零值</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ChannelZeroResult> SetSoftwareZeroAsync(string stationName, string channelId, double value, CancellationToken cancellationToken = default);
    }
}
