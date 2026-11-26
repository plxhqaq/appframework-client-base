// ============================================================================
//  文件：IInstrumentHeartbeatControl.cs
//  说明：可挂起心跳探测的仪器能力接口（G4-TH9110 心跳缺陷，可选实现）。
//        现场事实：仪表在测试流程忙时只自动返回结果帧，不响应 *IDN? 等
//        查询/探测指令——统一心跳服务此时会把好链路误判为失联（探测连续
//        失败 → DisconnectAsync 关链路，当场 abort 进行中的测试）；探测
//        还会占用传输层单查询等待槽，有把自动返回结果帧误吞成探测响应的风险。
//        因此测试流程用 <see cref="SuppressHeartbeat"/> 包住等待期：挂起期间
//        探测直接视为存活且不发任何指令，句柄释放后恢复常规探测。
// ============================================================================

namespace AppFramework.Hardware.Instrument;

/// <summary>
/// 可挂起心跳探测的仪器（「测试忙期不响应指令」类设备的可选能力）。
/// 不实现该接口的设备（探测在任意时刻都有效）无需任何处理。
/// </summary>
public interface IInstrumentHeartbeatControl
{
    /// <summary>
    /// 挂起心跳探测（引用计数，可嵌套挂起）。挂起期间
    /// <see cref="Abstractions.IHardwareDevice.ProbeAliveAsync"/> 直接视为存活且不下发任何探测指令。
    /// </summary>
    /// <returns>释放句柄；Dispose 时解除本次挂起、最后一层解除后恢复常规探测（重复 Dispose 安全）</returns>
    IDisposable SuppressHeartbeat();
}
