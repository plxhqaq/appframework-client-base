// ============================================================================
//  文件：ScanCheckState.cs
//  说明：条码校验状态（共用扫码工步基类）。循环、清洗、档案规则、外部准入校验、
//        超时与轮询节拍由 ScanStepStateBase 统一承担；本模块的成功/失败动作
//        （写序列号并进测试、失败回等待）全部落在 HipotTestContext 的
//        IScanStepHost 钩子里。现场无 PLC，无标志回写与等闸门。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Module.Integration;

namespace AppFramework.Module.HipotTest.States;

/// <summary>
/// 条码校验状态。进入时清空上轮校验残留；驻留行为见 <see cref="ScanStepStateBase{THost}"/>，
/// 校验通过后的动作见 <see cref="HipotTestContext"/>（校验通过即自动进测试）。
/// </summary>
public sealed class ScanCheckState : ScanStepStateBase<HipotTestContext>
{
    /// <param name="context">工位上下文</param>
    public ScanCheckState(HipotTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => HipotTestStates.ScanCheck;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 清空上轮校验结果；挂起条码不清（扫码枪/手动输入先写入再触发 Start 进入本状态，
        // 由驻留轮询消费；测试期间的残留由 Wait 进入时统一丢弃）
        Host.SerialNumber = null;
        return base.OnEnterAsync(context, cancellationToken);
    }
}
