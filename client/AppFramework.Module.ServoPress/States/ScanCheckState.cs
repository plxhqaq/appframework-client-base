// ============================================================================
//  文件：ScanCheckState.cs
//  说明：条码校验状态（共用扫码工步基类）。循环、清洗、档案规则、外部准入校验、
//        超时与轮询节拍由 ScanStepStateBase 统一承担；本模块的成功/失败动作
//        （写序列号并进参数下发、失败回待机）全部落在 ServoPressContext 的
//        IScanStepHost 钩子里。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Module.Integration;

namespace AppFramework.Module.ServoPress.States;

/// <summary>
/// 条码校验状态（伺服压机：一条产品一条码，校验通过即下发参数并启动压装）。
/// 进入时清空上轮校验残留；驻留行为见 <see cref="ScanStepStateBase{THost}"/>。
/// </summary>
public sealed class ScanCheckState : ScanStepStateBase<Runtime.ServoPressContext>
{
    /// <param name="context">工位上下文</param>
    public ScanCheckState(Runtime.ServoPressContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => ServoPressStates.ScanCheck;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 清空上轮校验结果；挂起条码不清（扫码枪/手动输入先写入再触发 Start 进入本状态）
        Host.SerialNumber = null;
        return base.OnEnterAsync(context, cancellationToken);
    }
}
