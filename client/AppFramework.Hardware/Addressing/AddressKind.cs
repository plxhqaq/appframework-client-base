namespace AppFramework.Hardware.Addressing;

/// <summary>
/// 通讯地址数据类型（协议无关超集：PLC 使用数值子集，采集器可用 Channel 表达通道语义）。
/// 前 6 个取值与旧 <c>PlcDataType</c> 的枚举成员逐一保持原序，保证序列化/switch 映射不漂移。
/// </summary>
public enum AddressKind
{
    /// <summary>布尔位</summary>
    Bool = 0,

    /// <summary>16 位有符号整数</summary>
    Int16 = 1,

    /// <summary>32 位有符号整数</summary>
    Int32 = 2,

    /// <summary>32 位单精度浮点数</summary>
    Float = 3,

    /// <summary>64 位双精度浮点数</summary>
    Double = 4,

    /// <summary>字符串</summary>
    String = 5,

    /// <summary>16 位无符号整数</summary>
    UInt16 = 6,

    /// <summary>32 位无符号整数</summary>
    UInt32 = 7,

    /// <summary>通道（采集器 slave:channel 等非寄存器寻址语义）</summary>
    Channel = 8,

    /// <summary>协议自定义（无法归入上述类型时使用，物理地址串自解释）</summary>
    Custom = 9,
}
