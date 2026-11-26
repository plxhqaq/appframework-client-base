using AppFramework.Hardware.Addressing;

namespace AppFramework.Hardware.PLC.Models
{
    /// <summary>
    /// PLC 寄存器定义与当前值
    /// </summary>
    public sealed class PlcRegister
    {
        /// <summary>
        /// 寄存器地址，格式由具体品牌实现定义（如 "D100"、"DB1.DBX0.0"）
        /// </summary>
        public string Address { get; init; } = string.Empty;

        /// <summary>
        /// 寄存器描述
        /// </summary>
        public string Description { get; init; } = string.Empty;

        /// <summary>
        /// 数据类型（统一地址词汇表）
        /// </summary>
        public AddressKind DataType { get; init; }

        /// <summary>
        /// 当前值。未读取时为 null
        /// </summary>
        public object? Value { get; init; }
    }
}
