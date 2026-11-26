// ============================================================================
//  文件：DownloadState.cs
//  说明：参数下发状态。把「工位设备级设置段 + 档案步序 + 触发方式」一次性写入 PLC
//        （含地址级变更检测），随后由下发器完成清报警、伺服使能、运行触发。
//        前置校验：PLC 已连接、档案至少有 1 步（空步序拒启动并提示）。
//        成功 → 重置采样器并开始采集 → Downloaded 进 Running；
//        关键失败（无步序/未连接/使能或触发写失败）→ DownloadFailed 回待机。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.States;

/// <summary>
/// 参数下发状态。驻留行为即下发全过程（一次），完成后立即迁移。
/// </summary>
public sealed class DownloadState : ServoPressStateBase
{
    /// <param name="context">工位上下文</param>
    public DownloadState(ServoPressContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => ServoPressStates.Download;

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        IServoPressTransport? plc = Context.Transport;
        if (plc is null || !plc.IsConnected)
        {
            Context.ErrorMessage = LanguageManager.Instance["SP_Err_PlcNotConnected"];
            await Context.FireEventAsync(ServoPressEvents.DownloadFailed).ConfigureAwait(false);
            return;
        }

        // 无步序拒启动：PLC 没有任务可执行，启动只会白等超时
        ServoPressStationSection station = Context.StationSection;
        if (Context.RunSettings is not { ActiveSteps.Count: > 0 })
        {
            Context.ErrorMessage = LanguageManager.Instance["SP_Err_NoStep"];
            await Context.FireEventAsync(ServoPressEvents.DownloadFailed).ConfigureAwait(false);
            return;
        }

        // 下发（变更检测 + 逐项容错；关键项失败在报告中给出 CriticalFailure）
        Context.DownloadProgress = new ServoPressDownloadProgress(0, 1, LanguageManager.Instance["SP_Download_Start"]);
        ServoPressDownloadReport report;
        try
        {
            report = await Context.ParameterWriter.WriteAsync(
                plc,
                station,
                Context.RunSettings,
                new InlineProgress(p => Context.DownloadProgress = p),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 通讯中断/PLC 异常：不产出结果，回待机并提示
            AppLogger.Warn($"[{Context.StationName}] 参数下发异常：{ex.Message}", "ServoPress", category: LogCategory.Test);
            Context.ErrorMessage = string.Format(LanguageManager.Instance["SP_Err_DownloadFailed"], ex.Message);
            Context.DownloadProgress = null;
            await Context.FireEventAsync(ServoPressEvents.DownloadFailed).ConfigureAwait(false);
            return;
        }

        if (!report.Succeeded)
        {
            Context.ErrorMessage = report.CriticalFailure;
            Context.DownloadProgress = null;
            await Context.FireEventAsync(ServoPressEvents.DownloadFailed).ConfigureAwait(false);
            return;
        }

        // 下发成功：重置采样器（步序切片 + 曲线缓冲）并开始采集，记录测试开始时刻
        Context.BeginNewRun();
        Context.TestStartedAt = DateTime.Now;
        Context.TestFinishedAt = null;

        AppLogger.Info(
            $"[{Context.StationName}] 参数下发完成：步序 {report.Steps} 个，写入 {report.Registers} 个寄存器，"
            + $"跳过 {report.Skipped} 个，错误 {report.Errors.Count} 条（条码 {Context.SerialNumber ?? "-"}）",
            "ServoPress", category: LogCategory.Test);

        await Context.FireEventAsync(ServoPressEvents.Downloaded).ConfigureAwait(false);
    }

    /// <summary>
    /// 同步转发的进度接收器（默认 <see cref="Progress{T}"/> 会经同步上下文投递，
    /// 在状态机后台线程下会产生无谓延迟与乱序；这里直接写上下文属性）。
    /// </summary>
    private sealed class InlineProgress(Action<ServoPressDownloadProgress> handler) : IProgress<ServoPressDownloadProgress>
    {
        private readonly Action<ServoPressDownloadProgress> _handler = handler;

        /// <inheritdoc />
        public void Report(ServoPressDownloadProgress value) => _handler(value);
    }
}
