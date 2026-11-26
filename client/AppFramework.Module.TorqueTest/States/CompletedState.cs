// ============================================================================
//  文件：CompletedState.cs
//  说明：测试完成状态。停止收集、组装 Go/Back/Total 曲线、刷新档案并执行
//        数据处理流程，结果存入工位上下文后自动复位。映射旧 StateCompleted。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Service.Profile.Manager;

namespace AppFramework.Module.TorqueTest.States;

/// <summary>
/// 测试完成状态。进入时停止数据收集、组装曲线（Go/Back/Total）、
/// 刷新测试档案并交由 <see cref="ProcessingGraphEngine"/> 执行数据链图，
/// 结果写入 <see cref="TorqueTestContext.CurrentResult"/> 供外部（UI/存储）消费；
/// 驻留行为为触发 <see cref="TorqueTestEvents.Reset"/> 回到等待状态。
/// </summary>
public sealed class CompletedState : TorqueTestStateBase
{
    private readonly IProfileManager _profileManager;
    private readonly ProcessingGraphEngine _graphEngine;

    /// <param name="context">工位上下文</param>
    /// <param name="profileManager">档案管理器（完成时刷新最新档案）</param>
    /// <param name="graphEngine">数据链图执行引擎</param>
    public CompletedState(TorqueTestContext context, IProfileManager profileManager, ProcessingGraphEngine graphEngine)
        : base(context)
    {
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _graphEngine = graphEngine ?? throw new ArgumentNullException(nameof(graphEngine));
    }

    /// <inheritdoc />
    public override string Name => TorqueTestStates.Completed;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 停止收集：提交末组均值并停止数据回调处理（订阅保留复用）
        Context.StopCollection();

        // 通知 PLC 测试已结束（旧程序 StateCompleted.Enter：TestEndFlag=1）
        // 离线降级：完成回调不得因 PLC 离线中断（曲线计算/复位必须继续）
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestEndFlagAddr, 1, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PlcNotConnectedException)
        {
            AppLogger.Warn($"[{Context.StationName}] PLC 离线，TestEndFlag=1 写入降级忽略（完成进入）", "TorqueTest", category: LogCategory.Test);
        }

        // 刷新最新档案（测试间隙档案可能被编辑；无档案工位 ProfileName 为空跳过）
        if (!string.IsNullOrWhiteSpace(Context.ProfileName))
        {
            Context.Profile = _profileManager.GetProfile(Context.ProfileName) ?? Context.Profile;
        }

        // 组装曲线：Go / Back / Total
        var curves = new Dictionary<string, CurveData>(StringComparer.Ordinal);
        CurveData go = Context.BuildGoCurve();
        if (!go.IsEmpty)
        {
            curves["Go"] = go;
        }
        CurveData back = Context.BuildBackCurve();
        if (!back.IsEmpty)
        {
            curves["Back"] = back;
        }
        CurveData total = Context.BuildTotalCurve();
        if (!total.IsEmpty)
        {
            curves["Total"] = total;
        }

        // 记录测试完成时间（数据链执行前；持久化服务据此计算时长与记录时间）
        Context.TestFinishedAt = DateTime.Now;

        // 执行数据链图（判定结果写入上下文；异常由状态机框架捕获转 Error）
        GraphExecutionResult result = _graphEngine.Execute(
            Context.Profile?.DataGraph ?? ProcessingGraphDefinition.CreateDefaultGraph(),
            curves,
            cancellationToken);
        Context.CurrentResult = result;

        // 单件全链路只留开始/结束两条 Information（其余迁移降 Debug）：
        // 这一条带上判定结论、条码、档案与节拍，现场按 SN 查日志即可还原单件经过
        TimeSpan elapsed = Context.TestStartedAt is { } started ? DateTime.Now - started : TimeSpan.Zero;
        AppLogger.Info(
            $"[{Context.StationName}] 测试完成：{(result.OverallOk ? "OK" : "NG")}（条码 {Context.SerialNumber ?? "-"}，"
            + $"档案 {Context.ProfileName ?? "-"}，耗时 {elapsed.TotalSeconds:F1}s）",
            "TorqueTest",
            category: LogCategory.Test);
    }

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 通知 PLC 测试完成回到待机（旧程序 StateCompleted：CollectFlag=6）
        // 离线降级：写失败不阻断复位，否则离线完成将卡在 Completed 无法回待机
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.CollectFlagAddr, 6, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PlcNotConnectedException)
        {
            AppLogger.Warn($"[{Context.StationName}] PLC 离线，CollectFlag=6 写入降级忽略（完成回待机）", "TorqueTest", category: LogCategory.Test);
        }

        // 结果已写入上下文，复位回到等待状态
        await Context.FireEventAsync(TorqueTestEvents.Reset).ConfigureAwait(false);
    }
}
