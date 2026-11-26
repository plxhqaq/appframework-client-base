namespace AppFramework.Hardware.Addressing;

/// <summary>
/// 硬件通讯地址读写权限（设备/模块代码内声明的固定属性，不进档案、不受用户/角色配置影响）。
/// 取值与语义对全部硬件统一（PLC 寄存器、采集器通道等共用一套词汇）。
/// </summary>
[Flags]
public enum AddressAccess
{
    /// <summary>不可访问</summary>
    None = 0,

    /// <summary>只读（监视类地址：Read 允许，Write 拒绝）</summary>
    Read = 1,

    /// <summary>只写（命令/下发类地址：Write 允许，Read 拒绝）</summary>
    Write = 2,

    /// <summary>可读写（握手/状态交互类地址）</summary>
    ReadWrite = Read | Write,
}
