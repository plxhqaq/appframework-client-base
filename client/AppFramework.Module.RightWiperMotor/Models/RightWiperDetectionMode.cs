namespace AppFramework.Module.RightWiperMotor.Models;

/// <summary>TR194 两种检测方式：转速来源不同，其余测试项流程一致。</summary>
public enum RightWiperDetectionMode
{
    /// <summary>外部传感器检测：负载转速读取 PLC 地址。</summary>
    ExternalSensor,

    /// <summary>陪测核心板接口检测：转速等数据读取 ADB 核心板。</summary>
    CompanionBoard,
}
