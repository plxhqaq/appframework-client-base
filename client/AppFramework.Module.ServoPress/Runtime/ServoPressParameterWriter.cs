// ============================================================================
//  文件：ServoPressParameterWriter.cs
//  说明：伺服压机参数下发器（每工位一份）。
//        职责：把「工位设备级设置段 + 档案步序 + 触发方式」写入 PLC，含变更检测与进度回调。
//
//        变更检测：每个地址缓存上次成功写入值，值未变则跳过（稳态近零写入，
//        64 步 × 23 字段全量下发约 1500 寄存器，跳过命中率极高）。
//        写入顺序（与老程序 LoadArchiveParams 对齐）：
//          传感器/机械（G0-10..15）→ 限位/保护（G0-38..42）→ 回原（G0-30..34, P9-13）
//          → 光幕/NG 动作（G0-50..52）→ 全闭环光栅（G0-70..80）→ 校正（G1）→ 位置补偿
//          → 物料检测 → 触发方式（G0-02/03）→ 步序（H 区，仅 StepSortNumber >= 1）
//          → 清报警（8192）→ 伺服使能（1300）→ 运行触发（F3-00 / P5-80）。
//        容错：单项失败记入 Errors 并继续（对齐老程序容错）；关键项（使能/触发方式）
//        失败即视为下发失败，由调用方回退待机。
//
//        说明：IO 组的 P5 功能分配寄存器（1300/1304/1321/…/1388）是 PLC 侧 IO 映射，
//        由 PLC 程序/触摸屏维护，上位机只读信号状态而不回写映射，避免写坏现场接线语义。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Runtime;

/// <summary>参数下发进度（供下载状态显示）</summary>
/// <param name="Completed">已完成写入项数</param>
/// <param name="Total">计划写入项数</param>
/// <param name="Message">当前阶段描述（资源键或文本）</param>
public readonly record struct ServoPressDownloadProgress(int Completed, int Total, string Message)
{
    /// <summary>完成百分比（0..100）</summary>
    public double Percent => Total <= 0 ? 0 : Math.Round(Completed * 100.0 / Total, 1);
}

/// <summary>参数下发结果报告</summary>
/// <param name="Steps">下发步序数</param>
/// <param name="Registers">实际写入寄存器数</param>
/// <param name="Skipped">因值未变跳过的寄存器数</param>
/// <param name="Errors">逐条错误（失败项不中断下发）</param>
/// <param name="CriticalFailure">关键项失败描述（非空 = 下发失败，调用方回退待机）</param>
public sealed record ServoPressDownloadReport(
    int Steps,
    int Registers,
    int Skipped,
    IReadOnlyList<string> Errors,
    string? CriticalFailure)
{
    /// <summary>空报告（尚未下发）</summary>
    public static ServoPressDownloadReport Empty { get; } = new(0, 0, 0, [], null);

    /// <summary>是否成功（无关键失败）</summary>
    public bool Succeeded => CriticalFailure is null;
}

/// <summary>
/// 伺服压机参数下发器：工位设置段 + 档案步序 → PLC（含变更检测与进度回调）。
/// </summary>
public sealed class ServoPressParameterWriter
{
    private readonly Dictionary<string, long> _lastWritten = new(StringComparer.Ordinal);

    /// <summary>最近一次下发报告</summary>
    public ServoPressDownloadReport LastReport { get; private set; } = ServoPressDownloadReport.Empty;

    /// <summary>清空变更检测缓存（PLC 重启/换机/现场手改后强制全量下发）</summary>
    public void ResetCache() => _lastWritten.Clear();

    /// <summary>
    /// 下发全部参数并清报警、使能、发出运行触发。
    /// </summary>
    /// <param name="plc">工位 PLC 客户端</param>
    /// <param name="station">工位设备级设置段（非步序参数）</param>
    /// <param name="profile">档案段（步序）；null = 无档案（仅下发设备参数）</param>
    /// <param name="progress">进度回调（可空）</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task<ServoPressDownloadReport> WriteAsync(
        IServoPressTransport plc,
        ServoPressStationSection station,
        ServoPressProfileSection? profile,
        IProgress<ServoPressDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plc);
        ArgumentNullException.ThrowIfNull(station);

        station.NormalizeCalibrationPoints();
        station.NormalizeCompensationPoints();

        IReadOnlyList<ServoPressStep> steps = profile?.ActiveSteps ?? [];

        // 进度总数必须与实际 Step() 调用次数严格相等（8 个固定阶段 + 每步 1 次
        // + 使能 + 运行触发），否则下载进度条永远走不满 100%，现场会误以为下发卡住。
        int total = 10 + steps.Count;
        int completed = 0;
        int written = 0;
        int skipped = 0;
        List<string> errors = [];
        string? criticalFailure = null;

        void Step(string message)
        {
            completed++;
            progress?.Report(new ServoPressDownloadProgress(completed, total, message));
        }

        // ---- 1) 传感器/机械（G0-10..15）----
        await WriteInt16Async("32778", station.SensorInstallDirection).ConfigureAwait(false);
        await WriteInt16Async("32779", station.ScrewLead).ConfigureAwait(false);
        await WriteInt16Async("32780", station.GearRatioNumerator).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.SensorNoLoadVoltage, station.SensorNoLoadVoltage).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.SensorRatedVoltage, station.SensorRatedVoltage).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.SensorPressureRating, station.SensorPressureRating).ConfigureAwait(false);
        Step("SP_Download_Sensor");

        // ---- 2) 限位/保护（G0-38..42）----
        await WriteInt32Async(ServoPressPlcAddresses.SoftLimitUpper, station.SoftLimitUpper).ConfigureAwait(false);
        await WriteInt32Async(ServoPressPlcAddresses.SoftLimitLower, station.SoftLimitLower).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.UpperLimitAction, station.UpperLimitAction).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.LowerLimitAction, station.LowerLimitAction).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.LightCurtainAction, station.LightCurtainAction).ConfigureAwait(false);
        Step("SP_Download_Limit");

        // ---- 3) 回原（G0-30..34 + P9-13）----
        await WriteInt16Async(ServoPressPlcAddresses.ReturnToOriginMode, station.ReturnToOriginMode).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.ReturnToOriginSpeed, station.ReturnToOriginSpeed).ConfigureAwait(false);
        await WriteInt16Async("32801", station.ReturnToOriginAccelMs).ConfigureAwait(false);
        await WriteInt16Async("32802", station.ReturnToOriginDecelMs).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.P9_13, station.P9_13).ConfigureAwait(false);
        Step("SP_Download_Origin");

        // ---- 4) 光幕/NG 动作（G0-50..53）----
        await WriteInt16Async(ServoPressPlcAddresses.TaskAfterGratingAction, (int)station.TaskAfterGratingAction).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.AfterNgAction, (int)station.AfterNgAction).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.BackAfterGratingAction, (int)station.BackAfterGratingAction).ConfigureAwait(false);
        await WriteInt16Async("32827", station.EmergencyStopAction).ConfigureAwait(false);
        Step("SP_Download_NgAction");

        // ---- 5) 全闭环光栅（G0-70..80）----
        await WriteInt16Async(ServoPressPlcAddresses.ClosedLoopEnable, station.ClosedLoopEnable).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.GratingResolution, station.GratingResolution).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.GratingDirection, station.GratingDirection).ConfigureAwait(false);
        await WriteInt16Async("32841", station.GratingFilterCount).ConfigureAwait(false);
        await WriteInt16Async("32842", station.GratingDeviationAction).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.GratingDeviationThreshold, station.GratingDeviationThreshold).ConfigureAwait(false);
        await WriteInt16Async("32844", station.PressureFilterCount).ConfigureAwait(false);
        await WriteInt16Async("32845", station.PositionFilterCount).ConfigureAwait(false);
        await WriteInt16Async("32846", station.ZeroDriftAutoCorrect).ConfigureAwait(false);
        await WriteInt16Async("32847", station.ZeroDriftSampleCount).ConfigureAwait(false);
        await WriteInt16Async("32848", station.ZeroDriftTolerance).ConfigureAwait(false);
        Step("SP_Download_ClosedLoop");

        // ---- 6) 传感器校正（G1，20 点 × 4 寄存器）----
        await WriteInt16Async(ServoPressPlcAddresses.CalibrationEnable, station.CalibrationEnabled ? 1 : 0).ConfigureAwait(false);
        if (station.CalibrationEnabled)
        {
            for (int i = 0; i < ServoPressPlcAddresses.CalibrationPointCount; i++)
            {
                ServoPressCalibrationPoint point = station.CalibrationPoints[i];
                await WriteInt16Async(ServoPressPlcAddresses.CalibrationAddress(i, 0).ToString(), point.SetPressureLow).ConfigureAwait(false);
                await WriteInt16Async(ServoPressPlcAddresses.CalibrationAddress(i, 1).ToString(), point.SetPressureHigh).ConfigureAwait(false);
                await WriteInt16Async(ServoPressPlcAddresses.CalibrationAddress(i, 2).ToString(), point.ActualPressureLow).ConfigureAwait(false);
                await WriteInt16Async(ServoPressPlcAddresses.CalibrationAddress(i, 3).ToString(), point.ActualPressureHigh).ConfigureAwait(false);
            }
        }

        Step("SP_Download_Calibration");

        // ---- 7) 位置补偿（2560 区，10 点 × 2 寄存器）+ 物料检测 ----
        await WriteInt16Async(ServoPressPlcAddresses.CompensationEnable, station.CompensationEnabled ? 1 : 0).ConfigureAwait(false);
        if (station.CompensationEnabled)
        {
            for (int i = 0; i < ServoPressPlcAddresses.CompensationPointCount; i++)
            {
                ServoPressCompensationPoint point = station.CompensationPoints[i];
                await WriteInt16Async(ServoPressPlcAddresses.CompensationAddress(i, 0).ToString(), point.PressureThreshold).ConfigureAwait(false);
                await WriteInt16Async(ServoPressPlcAddresses.CompensationAddress(i, 1).ToString(), point.PositionCoefficient).ConfigureAwait(false);
            }
        }

        await WriteInt16Async(ServoPressPlcAddresses.MaterialInspectionEnable, station.MaterialInspectionEnabled ? 1 : 0).ConfigureAwait(false);
        await WriteInt32Async("2582", station.MaterialInspectionThreshold).ConfigureAwait(false);
        Step("SP_Download_Compensation");

        // ---- 8) 触发方式与系统位 ----
        await WriteInt16Async(ServoPressPlcAddresses.G0_02, station.G0_02).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.G0_03, station.G0_03).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.G0_05, station.G0_05).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.P0_03, station.P0_03).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.P0_04, station.P0_04).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.P0_05, station.P0_05).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.P0_33, station.P0_33).ConfigureAwait(false);
        await WriteInt16Async(ServoPressPlcAddresses.P0_53, station.P0_53).ConfigureAwait(false);
        await WriteInt16Async(station.JogSpeedRegister.ToString(), station.JogSpeed).ConfigureAwait(false);

        Step("SP_Download_TriggerMode");

        // ---- 9) 步序（H 区，仅 StepSortNumber >= 1）----
        foreach (ServoPressStep step in steps)
        {
            await WriteStepAsync(step).ConfigureAwait(false);
            completed++;
            progress?.Report(new ServoPressDownloadProgress(
                completed,
                total,
                string.Format(LanguageManagerSafe("SP_Download_Step"), step.StepSortNumber)));
        }

        // ---- 10) 清报警 + 使能 + 运行触发 ----
        if (station.ClearAlarmOnStart)
        {
            if (!await TryWriteAsync(ServoPressPlcAddresses.AlarmClearSoftware, 1).ConfigureAwait(false))
            {
                criticalFailure ??= LanguageManagerSafe("SP_Err_ClearAlarmFailed");
            }

            await Task.Delay(Math.Max(20, station.AlarmClearPulseMs), cancellationToken).ConfigureAwait(false);
            await TryWriteAsync(ServoPressPlcAddresses.AlarmClearSoftware, 0).ConfigureAwait(false);
        }

        if (station.EnableServoOnStart)
        {
            if (!await TryWriteAsync(ServoPressPlcAddresses.ServoEnableWrite, 1).ConfigureAwait(false))
            {
                criticalFailure ??= LanguageManagerSafe("SP_Err_EnableFailed");
            }
        }

        Step("SP_Download_Enable");

        // 运行触发：F3-00（8960）或 P5-80（1360），按工位设置选择
        string triggerAddress = station.RunTriggerSource == ServoRunTriggerSource.PanelP5
            ? ServoPressPlcAddresses.RunTriggerPanel
            : ServoPressPlcAddresses.RunTriggerSoftware;
        if (!await TryWriteAsync(triggerAddress, 1).ConfigureAwait(false))
        {
            criticalFailure ??= LanguageManagerSafe("SP_Err_TriggerFailed");
        }

        Step("SP_Download_RunTrigger");

        LastReport = new ServoPressDownloadReport(steps.Count, written, skipped, errors, criticalFailure);

        AppLogger.Info(
            $"[ServoPress] 参数下发完成：步序 {steps.Count} 个，写入 {written} 个寄存器，跳过 {skipped} 个（值未变），"
            + $"错误 {errors.Count} 条{(criticalFailure is null ? string.Empty : $"，关键失败：{criticalFailure}")}",
            "ServoPress", category: LogCategory.Test);

        return LastReport;

        // ------------------------------------------------------------------
        // 本地写入封装（闭包捕获计数与错误表，保持方法体线性可读）
        // ------------------------------------------------------------------
        async Task<bool> WriteInt16Async(string address, int value)
        {
            long normalized = (short)Math.Clamp(value, short.MinValue, short.MaxValue);
            return await WriteCachedAsync(address, normalized, v => plc.WriteAsync(address, (short)v, cancellationToken)).ConfigureAwait(false);
        }

        async Task<bool> WriteInt32Async(string address, int value)
        {
            return await WriteCachedAsync(address, value, v => plc.WriteAsync(address, (int)v, cancellationToken)).ConfigureAwait(false);
        }

        async Task<bool> WriteCachedAsync(string address, long value, Func<long, Task> writer)
        {
            if (_lastWritten.TryGetValue(address, out long cached) && cached == value)
            {
                skipped++;
                return true;
            }

            try
            {
                await writer(value).ConfigureAwait(false);
                _lastWritten[address] = value;
                written++;
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{address}: {ex.Message}");
                AppLogger.Warn($"[ServoPress] 参数写入失败 {address} = {value}：{ex.Message}", "ServoPress", category: LogCategory.Config);
                return false;
            }
        }

        async Task<bool> TryWriteAsync(string address, int value)
        {
            // 关键命令（清报警/使能/触发）不受变更检测抑制：每次都要真实下发
            _lastWritten.Remove(address);
            return await WriteInt16Async(address, value).ConfigureAwait(false);
        }

        async Task WriteStepAsync(ServoPressStep step)
        {
            int index = step.StepSortNumber;
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 0).ToString(), step.StepTriggerConditions).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 1).ToString(), step.StepInstructioMode).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 2).ToString(), step.StepCompletionConditions).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 8).ToString(), step.StepCompletionOutputSignal).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 9).ToString(), step.StepLightCurtainSignalEnable).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 10).ToString(), step.StepPositiosMode).ConfigureAwait(false);
            await WriteInt32Async(ServoPressPlcAddresses.StepAddress(index, 11).ToString(), step.StepTargetPositios).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 15).ToString(), step.StepSpeedLimit).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 16).ToString(), step.StepAccelerationTime).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 17).ToString(), step.StepDecelerationTime).ConfigureAwait(false);
            await WriteInt32Async(ServoPressPlcAddresses.StepAddress(index, 20).ToString(), step.StepTargetPressure).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 22).ToString(), step.StepPidProportionalGain).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 23).ToString(), step.StepPidIntegralGain).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 24).ToString(), step.StepPidDifferentialGain).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 26).ToString(), step.StepPidCoefficient).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 36).ToString(), step.StepTimeHours).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 37).ToString(), step.StepTimeMinutes).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 38).ToString(), step.StepTimeSeconds).ConfigureAwait(false);
            await WriteInt16Async(ServoPressPlcAddresses.StepAddress(index, 39).ToString(), step.StepTimeMilliseconds).ConfigureAwait(false);
            await WriteInt32Async(ServoPressPlcAddresses.StepAddress(index, 40).ToString(), step.StepPositiosMin).ConfigureAwait(false);
            await WriteInt32Async(ServoPressPlcAddresses.StepAddress(index, 42).ToString(), step.StepPositiosMax).ConfigureAwait(false);
            await WriteInt32Async(ServoPressPlcAddresses.StepAddress(index, 44).ToString(), step.StepPressureMin).ConfigureAwait(false);
            await WriteInt32Async(ServoPressPlcAddresses.StepAddress(index, 46).ToString(), step.StepPressureMax).ConfigureAwait(false);
        }
    }

    /// <summary>本地化取词（逻辑层不引 UI；缺键回退键名，避免抛异常打断下发）</summary>
    private static string LanguageManagerSafe(string key) =>
        AppFramework.Core.Internationalization.LanguageManager.Instance[key];
}
