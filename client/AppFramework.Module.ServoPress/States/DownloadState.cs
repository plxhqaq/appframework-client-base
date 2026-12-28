// ============================================================================
//  文件：DownloadState.cs
//  说明：档案下发状态。校验档案 → 下发步序（合并块写）+ 确保 G0-02/G0-03 与触发模式一致
//        → 回读步序校验；不自动清报警/使能/触发（由武装前置与操作员命令显式执行）。
//        成功 → Downloaded 进入 Running（软件模式等待 IO 触发；IO/混合等待压机启动）。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.States;

public sealed class DownloadState : ServoPressStateBase
{
    public DownloadState(ServoPressContext context) : base(context)
    {
    }

    public override string Name => ServoPressStates.Download;

    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        IServoPressTransport? transport = Context.Transport;
        if (transport is null || !transport.IsConnected)
        {
            Context.ErrorMessage = LanguageManager.Instance["SP_Err_PlcNotConnected"];
            await Context.FireEventAsync(ServoPressEvents.DownloadFailed).ConfigureAwait(false);
            return;
        }

        ServoPressStationSection station = Context.StationSection;
        ServoPressProfileSection? profile = Context.RunSettings;
        if (profile is null || profile.ActiveSteps.Count == 0)
        {
            Context.ErrorMessage = LanguageManager.Instance["SP_Err_NoStep"];
            await Context.FireEventAsync(ServoPressEvents.DownloadFailed).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<string> validationErrors = profile.Validate();
        if (validationErrors.Count > 0)
        {
            Context.ErrorMessage = "档案校验失败：" + string.Join("；", validationErrors.Take(3));
            await Context.FireEventAsync(ServoPressEvents.DownloadFailed).ConfigureAwait(false);
            return;
        }

        Context.DownloadProgress = new ServoPressDownloadProgress(0, 1, LanguageManager.Instance["SP_Download_Start"]);
        ServoPressDownloadReport report;
        try
        {
            report = await Context.ParameterWriter.WriteAsync(
                transport,
                station,
                profile,
                new InlineProgress(p => Context.DownloadProgress = p),
                cancellationToken).ConfigureAwait(false);

            if (report.Succeeded)
            {
                IReadOnlyList<string> verifyErrors = await Context.ParameterWriter.VerifyStepsAsync(transport, profile, cancellationToken).ConfigureAwait(false);
                if (verifyErrors.Count > 0)
                {
                    report = report with { Errors = [.. report.Errors, .. verifyErrors], CriticalFailure = verifyErrors[0] };
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[{Context.StationName}] 档案下发异常：{ex.Message}", "ServoPress", category: LogCategory.Test);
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

        Context.PrepareNewRun();
        Context.MarkProfileDownloaded();
        Context.DownloadProgress = null;
        Context.TriggerStatusText = station.TriggerMode == ServoPressTriggerMode.Software
            ? "档案已下发，等待启动信号"
            : "档案已下发，等待压机 IO 启动";

        AppLogger.Info(
            $"[{Context.StationName}] 档案下发完成：步序 {report.Steps} 个，写入 {report.Registers} 个寄存器，跳过 {report.Skipped} 个（条码 {Context.SerialNumber ?? "-"}）",
            "ServoPress", category: LogCategory.Test);

        await Context.FireEventAsync(ServoPressEvents.Downloaded).ConfigureAwait(false);
    }

    private sealed class InlineProgress(Action<ServoPressDownloadProgress> handler) : IProgress<ServoPressDownloadProgress>
    {
        public void Report(ServoPressDownloadProgress value) => handler(value);
    }
}
