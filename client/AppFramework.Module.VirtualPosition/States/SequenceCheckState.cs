// ============================================================================
//  文件：SequenceCheckState.cs
//  说明：序列号校验状态（共用扫码工步基类）。循环、超时与校验段由
//        ScanStepStateBase 统一承担；本模块的成功/失败动作（写扫码标志、
//        留守等 PLC 采集标志 11、失败回写）全部落在 VirtualPositionContext 的
//        IScanStepHost 钩子里。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Module.Integration;

namespace AppFramework.Module.VirtualPosition.States;

/// <summary>
/// 序列号校验状态。进入时清空上轮校验残留；通过/失败/超时后的模块动作见
/// <see cref="VirtualPositionContext"/>（入口约束：清零检查只能由 PLC 采集标志 11 驱动，
/// 等闸门也在上下文中完成）。
/// </summary>
public sealed class SequenceCheckState : ScanStepStateBase<VirtualPositionContext>
{
    /// <param name="context">工位上下文</param>
    public SequenceCheckState(VirtualPositionContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => VirtualPositionStates.SequenceCheck;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 清空上轮校验结果；挂起条码不清（扫码枪/手动输入先写入再触发 Start 进入本状态，
        // 由驻留轮询消费；测试期间的残留由 Wait 进入时统一丢弃）
        Host.SerialNumber = null;
        return base.OnEnterAsync(context, cancellationToken);
    }
}
