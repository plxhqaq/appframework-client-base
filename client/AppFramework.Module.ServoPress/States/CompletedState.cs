// ============================================================================
//  文件：CompletedState.cs
//  说明：测试完成状态（结果驻留）。进入时由 ServoPressResultComposer 把
//        「档案步序 + 逐步切片 + 曲线原始点」合成为数据链统一结果
//        （每步 压力/位移 两个测试项 + 总结果 + 曲线持久化请求）写入上下文；
//        驻留期间无行为，待清码（Completed --Reset--> Wait）或下一轮启动时刷新。
//        与 Hipot 一致：不自动复位（结果常驻供主页与持久化消费）。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;

namespace AppFramework.Module.ServoPress.States;

/// <summary>
/// 测试完成状态：合成结果并驻留。
/// </summary>
public sealed class CompletedState : ServoPressStateBase
{
    /// <param name="context">工位上下文</param>
    public CompletedState(ServoPressContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => ServoPressStates.Completed;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        ServoPressSnapshot snapshot = Context.LatestSnapshot;

        // PLC 侧 NG 判定：NG 信号置位 / 伺服状态=30 产品NG / 本轮有错误信息（故障·超时）
        bool plcNg = snapshot.NgSignal != 0
            || snapshot.State == (int)ServoDriverState.ProductNg
            || !string.IsNullOrWhiteSpace(Context.ErrorMessage);

        (double[] x, double[] y) curve = Context.Sampler.GetCurveSnapshot();
        GraphExecutionResult result = ServoPressResultComposer.Compose(
            Context.RunSettings,
            Context.Sampler.StepSamples,
            curve,
            Context.StationSection,
            plcNg);

        Context.CurrentResult = result;

        TimeSpan elapsed = Context.TestStartedAt is { } started && Context.TestFinishedAt is { } finished
            ? finished - started
            : TimeSpan.Zero;
        AppLogger.Info(
            $"[{Context.StationName}] 测试完成：总结果 {(result.OverallOk ? "OK" : "NG")}"
            + $"（条码 {Context.SerialNumber ?? "-"}，档案 {Context.ProfileName ?? "-"}，"
            + $"步序 {Context.Sampler.StepSamples.Count} 个，曲线点 {curve.x.Length} 个，"
            + $"耗时 {elapsed.TotalSeconds:F1}s）",
            "ServoPress", category: LogCategory.Test);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 结果驻留：无驻留行为，等待清码/复位事件（Completed --Reset--> Wait）
        return Task.CompletedTask;
    }
}
