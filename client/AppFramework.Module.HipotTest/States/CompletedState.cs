// ============================================================================
//  文件：CompletedState.cs
//  说明：测试完成状态（结果驻留）。进入时由结果合成器把仪表步骤结果合成为
//        数据链统一结果（4 测试项 + 总结果=两步判定之与）写入上下文；
//        驻留行为为空——结果常驻供主页/持久化消费，待清码（Completed --Reset--> Wait）
//        或下一轮测试开启时刷新。与 TorqueTest 的差异：不自动复位。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.HipotTest.States;

/// <summary>
/// 测试完成状态。进入时合成结果（缺失步骤判 NG）并写入
/// <see cref="HipotTestContext.CurrentResult"/> 供外部（UI/持久化）消费；
/// 驻留期间等待清码/复位事件回到待机。
/// </summary>
public sealed class CompletedState : HipotTestStateBase
{
    /// <param name="context">工位上下文</param>
    public CompletedState(HipotTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => HipotTestStates.Completed;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 合成数据链结果（判定在仪表侧完成、此处映射为测试项；测试完成时间已在收尾时记录）
        GraphExecutionResult result = HipotTestResultComposer.Compose(Context.StepResults);
        Context.CurrentResult = result;

        // 单件全链路只留开始/结束两条 Information（中间迁移降 Debug）：
        // 这一条带上判定结论、条码、档案与节拍，现场按 SN 查日志即可还原单件经过
        TimeSpan elapsed = Context.TestStartedAt is { } started && Context.TestFinishedAt is { } finished
            ? finished - started
            : TimeSpan.Zero;
        AppLogger.Info(
            $"[{Context.StationName}] 测试完成：总结果 {(result.OverallOk ? "OK" : "NG")}（条码 {Context.SerialNumber ?? "-"}，"
            + $"档案 {Context.ProfileName ?? "-"}，耗时 {elapsed.TotalSeconds:F1}s）",
            "HipotTest", category: LogCategory.Test);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 结果驻留：无驻留行为，等待清码/复位事件（Completed --Reset--> Wait）
        return Task.CompletedTask;
    }
}
