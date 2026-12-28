// ============================================================================
//  文件：ServoPressTriggerEnums.cs
//  说明：触发模式/软件触发逻辑/第二触发点来源/串口接口类型/测后动作等枚举。
// ============================================================================

namespace AppFramework.Module.ServoPress.Models;

/// <summary>触发模式（与 G0-02 联动：Software→1，Hybrid→2，Io→0）。</summary>
public enum ServoPressTriggerMode
{
    Software = 0,
    Hybrid = 1,
    Io = 2
}

/// <summary>软件触发逻辑：普通单输入 / 双 IO（启动运行 + 第二触发点）。</summary>
public enum ServoPressSoftwareTriggerLogic
{
    Normal = 0,
    DualIo = 1
}

/// <summary>双 IO 第二触发点来源：功能输入位（U5-17）或物理输入端子（U5-15）。</summary>
public enum ServoPressSecondTriggerSource
{
    FunctionalInput = 0,
    RawInput = 1
}

/// <summary>串口物理接口类型（默认优先 RS485；RS232 为厂商内置调试口可选）。</summary>
public enum ServoPressInterfaceType
{
    Rs485 = 0,
    Rs232 = 1
}

/// <summary>测试完成后的动作（复位/回原由操作员主页按钮或自动动作按配置执行）。</summary>
public enum ServoPressAfterCompletedAction
{
    None = 0,
    AutoHome = 1
}
