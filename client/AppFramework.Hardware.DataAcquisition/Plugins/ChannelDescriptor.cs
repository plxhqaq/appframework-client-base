namespace AppFramework.Hardware.DataAcquisition.Plugins
{
    /// <summary>
    /// 采集器通道描述（插件声明的数据通道，供工位 X/Y 轴下拉选择）。
    /// </summary>
    public sealed class ChannelDescriptor
    {
        /// <summary>通道 Id（配置持久化键，须在插件内唯一，如 Encoder/Weight）</summary>
        public required string Id { get; init; }

        /// <summary>本地化显示名资源键（如 HSW_ChannelEncoder）</summary>
        public required string DisplayNameKey { get; init; }

        /// <summary>
        /// 默认显示单位（可选，如 "mm"、"N.mm"、"kg"）：仅影响呈现，数值仍由换算系数决定。
        /// 未声明时为 null（显示不留空则等同旧行为，去掉硬编码单位）。设备调试页读取本值作为单位输入框初值/占位。
        /// </summary>
        public string? DefaultUnit { get; init; }

        /// <summary>
        /// 物理量类别（可选）：工位通道解析据此把编码器（角度/位移）排到 X 主轴、
        /// 模拟量（扭矩/力值）排到 Y 力值，避免描述符声明顺序（如 C2A4 模拟量在前）导致 X/Y 错配。
        /// 未声明时不参与排序。
        /// </summary>
        public ChannelQuantity Quantity { get; init; } = ChannelQuantity.Unknown;
    }
}
