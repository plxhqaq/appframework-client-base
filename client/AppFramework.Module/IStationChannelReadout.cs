// ============================================================================
//  文件：IStationChannelReadout.cs
//  说明：工位主页顶部「实时通道读数」卡片的数据来源契约。
//        宿主共享主页只负责渲染两行读数（标签 + 值），不认识具体模块；
//        需要该卡片的模块（扭力/虚位等双通道采集模块）在描述符
//        IModuleUiContribution.CreateStationChannelReadout 中返回本接口实例，
//        读数与「设备调试」页同源（ICollectorChannelSource.ReadRealtimeSnapshot，
//        通道显示名与显示单位解析口径亦一致）。
//        返回 null = 不显示卡片（如耐压等无该读数的模块）。
// ============================================================================

namespace AppFramework.Module
{
    /// <summary>
    /// 主页顶部实时通道读数来源：模块按需贡献，宿主共享主页按刷新周期（~200ms）调用一次。
    /// </summary>
    public interface IStationChannelReadout
    {
        /// <summary>
        /// 读取当前最新通道读数（按工位绑定通道顺序，最多取前两项）。
        /// 未绑定通道时返回空集合（宿主据此隐藏卡片）；
        /// 已绑定但尚无数据时返回带 "--" 占位值的项（卡片保持可见，避免布局跳变）。
        /// </summary>
        IReadOnlyList<StationChannelReading> Read();
    }

    /// <summary>单通道读数（标签与值均已由模块本地化/格式化，宿主不做二次加工）。</summary>
    /// <param name="Label">通道显示名（采集器自定义名优先，插件本地化默认名兜底）</param>
    /// <param name="ValueText">已格式化的读数文本（含显示单位；无数据为 "--"）</param>
    public sealed record StationChannelReading(string Label, string ValueText);
}
