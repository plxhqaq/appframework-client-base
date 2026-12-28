// ============================================================================
//  文件：ServoPressParameterWriter.cs
//  说明：伺服压机参数读写器（寄存器清单驱动）。
//        · 设备设置按 9 页签分类从压机读取/写回/回读校验（含 P5-91 物料检测、PA 位置补偿、G1 校正）；
//        · 连续文档寄存器合并为 Modbus 0x10 块写；读取允许小间隙合并为 0x03 块读；
//        · 步序下发按 6 个文档连续段写（29 寄存器/步，不触碰保留位），带步序签名缓存；
//        · 触发模式联动 G0-02/G0-03；**不自动清报警/不自动使能/不自动触发运行**
//          （这些动作由武装流程/操作员命令显式执行，避免“下载即启动”）。
// ============================================================================

using System.Diagnostics;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Runtime;

/// <summary>参数下发进度（供下载状态显示）。</summary>
public readonly record struct ServoPressDownloadProgress(int Completed, int Total, string Message)
{
    public double Percent => Total <= 0 ? 0 : Math.Round(Completed * 100.0 / Total, 1);
}

/// <summary>参数读写/下发结果报告。</summary>
public sealed record ServoPressDownloadReport(
    int Steps,
    int Registers,
    int Skipped,
    IReadOnlyList<string> Errors,
    string? CriticalFailure)
{
    public static ServoPressDownloadReport Empty { get; } = new(0, 0, 0, [], null);
    public bool Succeeded => CriticalFailure is null;

    /// <summary>本次实际发生变化的“需断电重启生效”参数功能码（P0-05/G0-72）。</summary>
    public IReadOnlyList<string> PowerCycleCodes { get; init; } = [];

    public bool RequiresPowerCycle => PowerCycleCodes.Count > 0;

    /// <summary>写入设备参数前是否自动断开了压机使能。</summary>
    public bool ServoDisabledForWrite { get; init; }

    /// <summary>写入完成后是否已自动恢复原软件使能状态。</summary>
    public bool ServoEnableRestored { get; init; }
}

/// <summary>伺服压机参数读写器：按寄存器清单读写设备设置与步序。</summary>
public sealed class ServoPressParameterWriter
{
    private readonly Dictionary<string, long> _lastWritten = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _lastStepSignatures = [];

    public ServoPressDownloadReport LastReport { get; private set; } = ServoPressDownloadReport.Empty;

    public void ResetCache()
    {
        _lastWritten.Clear();
        _lastStepSignatures.Clear();
    }

    // ========================================================================
    // 编解码
    // ========================================================================

    public static ushort[] EncodeDescriptor(ServoPressRegisterDescriptor descriptor, long value)
    {
        if (descriptor.RegisterCount == 1)
        {
            return descriptor.ValueKind == ServoPressSettingValueKind.Signed16
                ? [unchecked((ushort)(short)value)]
                : [(ushort)(value & 0xFFFF)];
        }

        uint raw = unchecked((uint)(int)value);
        return [(ushort)(raw & 0xFFFF), (ushort)(raw >> 16)];
    }

    public static long DecodeDescriptor(ServoPressRegisterDescriptor descriptor, ReadOnlySpan<ushort> registers)
    {
        if (descriptor.RegisterCount == 1)
        {
            return descriptor.ValueKind == ServoPressSettingValueKind.Signed16
                ? unchecked((short)registers[0])
                : registers[0];
        }

        uint raw = (uint)registers[0] | ((uint)registers[1] << 16);
        return descriptor.ValueKind == ServoPressSettingValueKind.Signed32
            ? unchecked((int)raw)
            : raw;
    }

    private static ushort[] EncodeStepSegment(ServoPressStep step, int offset, int length)
    {
        ushort[] values = new ushort[length];
        foreach (ServoPressStepFieldDescriptor field in ServoPressRegisterCatalog.StepFields)
        {
            if (field.Offset < offset || field.Offset >= offset + length)
            {
                continue;
            }

            long value = step.GetStepFieldValue(field.Offset);
            int idx = field.Offset - offset;
            if (field.RegisterCount == 1)
            {
                values[idx] = field.ValueKind == ServoPressSettingValueKind.Signed16
                    ? unchecked((ushort)(short)value)
                    : (ushort)(value & 0xFFFF);
            }
            else
            {
                uint raw = unchecked((uint)(int)value);
                values[idx] = (ushort)(raw & 0xFFFF);
                values[idx + 1] = (ushort)(raw >> 16);
            }
        }
        return values;
    }

    private static void DecodeStepSegment(ServoPressStep step, int offset, ReadOnlySpan<ushort> values)
    {
        foreach (ServoPressStepFieldDescriptor field in ServoPressRegisterCatalog.StepFields)
        {
            if (field.Offset < offset || field.Offset >= offset + values.Length)
            {
                continue;
            }

            int idx = field.Offset - offset;
            long value = field.RegisterCount == 1
                ? (field.ValueKind == ServoPressSettingValueKind.Signed16 ? unchecked((short)values[idx]) : values[idx])
                : (field.ValueKind == ServoPressSettingValueKind.Signed32
                    ? unchecked((int)((uint)values[idx] | ((uint)values[idx + 1] << 16)))
                    : (uint)values[idx] | ((uint)values[idx + 1] << 16));
            step.SetStepFieldValue(field.Offset, checked((int)Math.Clamp(value, int.MinValue, int.MaxValue)));
        }
    }

    private static string StepSignature(ServoPressStep step) =>
        string.Join(",", ServoPressRegisterCatalog.StepFields.Select(f => step.GetStepFieldValue(f.Offset).ToString()));

    // ========================================================================
    // 设备设置读取/写入（按页签分类）
    // ========================================================================

    /// <summary>从压机读取全部/指定分类设置到 section.PressValues。</summary>
    public async Task<IReadOnlyList<string>> ReadDeviceSettingsAsync(
        IServoPressTransport transport,
        ServoPressStationSection section,
        IReadOnlyCollection<ServoPressSettingCategory>? categories = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(section);
        section.Normalize();

        IReadOnlyList<ServoPressRegisterDescriptor> selected = ServoPressRegisterCatalog.All
            .Where(d => categories is null || categories.Contains(d.Category))
            .OrderBy(d => d.Address)
            .ToList();
        List<string> errors = [];

        // 合并为块读：相邻地址间隔 ≤8 且总长度 ≤120（只读，不写间隙）
        int i = 0;
        while (i < selected.Count)
        {
            int start = selected[i].Address;
            int end = start + selected[i].RegisterCount;
            int j = i + 1;
            while (j < selected.Count)
            {
                ServoPressRegisterDescriptor next = selected[j];
                if (next.Address - end > 8 || next.Address + next.RegisterCount - start > 120)
                {
                    break;
                }
                end = Math.Max(end, next.Address + next.RegisterCount);
                j++;
            }

            try
            {
                ushort[] block = await transport.ReadHoldingRegistersAsync(start, end - start, ServoPressRequestPriority.Low, cancellationToken).ConfigureAwait(false);
                for (int k = i; k < j; k++)
                {
                    ServoPressRegisterDescriptor d = selected[k];
                    int offset = d.Address - start;
                    long value = DecodeDescriptor(d, block.AsSpan(offset, d.RegisterCount));
                    section.SetPressValue(d.Code, value);
                    _lastWritten[d.Code] = section.GetPressValue(d.Code);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"读取 {start}..{end - 1} 失败：{ex.Message}");
            }

            i = j;
        }

        // 读回触发方式后同步软件模式（G0-02: 0 IO / 1 通讯 / 2 混合），避免面板模式与压机不一致
        if (categories is null || categories.Contains(ServoPressSettingCategory.Trigger))
        {
            section.TriggerMode = section.GetPressInt("G0-02") switch
            {
                0 => ServoPressTriggerMode.Io,
                1 => ServoPressTriggerMode.Software,
                2 => ServoPressTriggerMode.Hybrid,
                _ => section.TriggerMode
            };
            section.SyncTriggerModeRegisters();
        }

        return errors;
    }

    /// <summary>
    /// 把设置写入压机（严格连续文档段合并 0x10；默认仅写相对缓存变化的项）。
    /// 写入设备参数前自动断开软件使能（若处于使能状态且为软件使能模式），写入后按条件恢复；
    /// 修改 P0-05/G0-72 等需断电重启参数时在报告中明确提示（不自动恢复使能）。
    /// 步序写入（<see cref="WriteAsync"/>）不走此流程、不要求断使能。
    /// </summary>
    public async Task<ServoPressDownloadReport> WriteDeviceSettingsAsync(
        IServoPressTransport transport,
        ServoPressStationSection section,
        IReadOnlyCollection<ServoPressSettingCategory>? categories = null,
        bool force = false,
        IProgress<ServoPressDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(section);
        section.Normalize();

        List<ServoPressRegisterDescriptor> selected = ServoPressRegisterCatalog.All
            .Where(d => categories is null || categories.Contains(d.Category))
            .Where(d => force || !_lastWritten.TryGetValue(d.Code, out long cached) || cached != section.GetPressValue(d.Code))
            .OrderBy(d => d.Address)
            .ToList();

        if (selected.Count == 0)
        {
            ServoPressDownloadReport empty = new(0, 0, 0, [], null);
            LastReport = empty;
            return empty;
        }

        // 0) 设备参数写入前确保压机已断开使能（步序写入不需要）
        bool wasEnabled = false;
        bool disabledByUs = false;
        if (selected.Any(d => ServoPressRegisterCatalog.RequiresServoDisabledForWrite(d.Code)))
        {
            progress?.Report(new ServoPressDownloadProgress(0, selected.Count, "检查并断开压机使能"));
            try
            {
                (bool ok, bool enabledBefore, bool disabledNow, string? disableError) =
                    await EnsureServoDisabledAsync(transport, section, cancellationToken).ConfigureAwait(false);
                wasEnabled = enabledBefore;
                disabledByUs = disabledNow;
                if (!ok)
                {
                    string error = disableError ?? "压机仍处于使能状态，无法写入设备参数";
                    ServoPressDownloadReport blocked = new(0, 0, 0, [error], error)
                    {
                        ServoDisabledForWrite = disabledNow
                    };
                    LastReport = blocked;
                    return blocked;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                string error = $"断开压机使能失败：{ex.Message}";
                ServoPressDownloadReport failed = new(0, 0, 0, [error], error);
                LastReport = failed;
                return failed;
            }
        }

        // 需断电重启参数：仅在值确实发生变化时提示
        List<string> powerCycleCodes = [];
        foreach (ServoPressRegisterDescriptor d in selected.Where(d => ServoPressRegisterCatalog.RequiresPowerCycle(d.Code)))
        {
            long desired = section.GetPressValue(d.Code);
            bool differs;
            if (_lastWritten.TryGetValue(d.Code, out long cached))
            {
                differs = cached != desired;
            }
            else
            {
                try
                {
                    ushort[] current = await transport.ReadHoldingRegistersAsync(
                        d.Address, d.RegisterCount, ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
                    differs = DecodeDescriptor(d, current) != desired;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    differs = true;
                }
            }
            if (differs)
            {
                powerCycleCodes.Add(d.Code);
            }
        }

        int total = selected.Count;
        int completed = 0;
        int writtenRegisters = 0;
        int skipped = 0;
        List<string> errors = [];

        int i = 0;
        while (i < selected.Count)
        {
            int start = selected[i].Address;
            int end = start + selected[i].RegisterCount;
            int j = i + 1;
            // 仅合并严格连续、无保留间隙的文档寄存器
            while (j < selected.Count && selected[j].Address == end)
            {
                end = selected[j].Address + selected[j].RegisterCount;
                j++;
            }

            if (end - start > 123)
            {
                // 超长段拆分为多次写（当前清单不会出现，防御）
                j = i;
                end = start;
                while (j < selected.Count && selected[j].Address == end && end - start + selected[j].RegisterCount <= 123)
                {
                    end += selected[j].RegisterCount;
                    j++;
                }
            }

            List<ushort> values = [];
            for (int k = i; k < j; k++)
            {
                ServoPressRegisterDescriptor d = selected[k];
                values.AddRange(EncodeDescriptor(d, section.GetPressValue(d.Code)));
            }

            try
            {
                await transport.WriteHoldingRegistersAsync(start, values, ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
                writtenRegisters += values.Count;
                for (int k = i; k < j; k++)
                {
                    _lastWritten[selected[k].Code] = section.GetPressValue(selected[k].Code);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"写入 {start}..{end - 1} 失败：{ex.Message}");
            }

            completed += j - i;
            progress?.Report(new ServoPressDownloadProgress(completed, total, $"写入 {start}..{end - 1}"));
            i = j;
        }

        // 写入成功且未涉及断电重启参数时，恢复写入前的软件使能状态
        bool restored = false;
        if (errors.Count == 0 && wasEnabled && disabledByUs && powerCycleCodes.Count == 0)
        {
            try
            {
                await ServoPressCommandExecutor.EnableSoftwareAsync(transport, cancellationToken).ConfigureAwait(false);
                restored = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"参数已写入，但恢复软件使能失败：{ex.Message}");
            }
        }

        skipped += Math.Max(0, total - completed);
        ServoPressDownloadReport report = new(0, writtenRegisters, skipped, errors, errors.Count > 0 ? errors[0] : null)
        {
            PowerCycleCodes = powerCycleCodes,
            ServoDisabledForWrite = disabledByUs,
            ServoEnableRestored = restored
        };
        LastReport = report;
        return report;
    }

    private static async Task<(bool Ok, bool WasEnabled, bool DisabledByUs, string? Error)> EnsureServoDisabledAsync(
        IServoPressTransport transport,
        ServoPressStationSection section,
        CancellationToken cancellationToken)
    {
        ushort[] snapshotRegs = await transport.ReadHoldingRegistersAsync(
            ServoPressPlcAddresses.SnapshotBlockStart,
            ServoPressPlcAddresses.SnapshotBlockLength,
            ServoPressRequestPriority.High,
            cancellationToken).ConfigureAwait(false);
        ServoPressSnapshot snapshot = ServoPressSampler.DecodeSnapshotBlock(snapshotRegs);
        if (snapshot.EnableState == 0)
        {
            return (true, false, false, null);
        }

        // 运行/点动/回原/等待下一步/暂停中禁止写设备参数，避免断使能导致中途急停
        ServoDriverState state = (ServoDriverState)snapshot.State;
        if (snapshot.IsBusy || state is not (
            ServoDriverState.Disable
            or ServoDriverState.StandbyAuto
            or ServoDriverState.StandbyManual
            or ServoDriverState.ProductNg))
        {
            return (false, true, false,
                $"压机当前状态码 {snapshot.State}（运行/运动/暂停中），禁止写入设备参数；请先停止运行并断开使能后再写入");
        }

        // 读取压机实际 P0-03：只有软件使能模式（2）才可由软件断开
        ushort[] modeReg = await transport.ReadHoldingRegistersAsync(
            ServoPressPlcAddresses.EnableModeRegister,
            1,
            ServoPressRequestPriority.High,
            cancellationToken).ConfigureAwait(false);
        int enableMode = modeReg[0];
        if (enableMode != 2)
        {
            return (false, true, false,
                $"压机处于使能状态且当前为{(enableMode == 1 ? " IO 使能" : "非软件使能")}模式（P0-03={enableMode}），请先断开外部使能后再写入设备参数");
        }

        await ServoPressCommandExecutor.DisableSoftwareAsync(transport, cancellationToken).ConfigureAwait(false);

        int timeoutMs = Math.Clamp(section.EnableDisableTimeoutMs, 200, 10000);
        int debounceMs = Math.Clamp(section.SignalDebounceMs, 0, 2000);
        int pollDelayMs = Math.Clamp(section.SignalPollIntervalMs, 20, 200);
        Stopwatch sw = Stopwatch.StartNew();
        DateTimeOffset? zeroSince = null;
        while (true)
        {
            ushort[] current = await transport.ReadHoldingRegistersAsync(
                ServoPressPlcAddresses.EnableStateRegister,
                1,
                ServoPressRequestPriority.High,
                cancellationToken).ConfigureAwait(false);
            DateTimeOffset now = DateTimeOffset.Now;
            if (current[0] == 0)
            {
                if (debounceMs <= 0)
                {
                    return (true, true, true, null);
                }
                zeroSince ??= now;
                if ((now - zeroSince.Value).TotalMilliseconds >= debounceMs)
                {
                    return (true, true, true, null);
                }
            }
            else
            {
                zeroSince = null;
            }

            if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                return (false, true, true, $"已发送软件断使能命令，但等待 {timeoutMs}ms 后压机仍未断开使能，未写入设备参数");
            }

            await Task.Delay(pollDelayMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>写后按分类回读并比对；返回不一致地址列表（空=一致）。</summary>
    public async Task<IReadOnlyList<string>> VerifyDeviceSettingsAsync(
        IServoPressTransport transport,
        ServoPressStationSection section,
        IReadOnlyCollection<ServoPressSettingCategory>? categories = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(section);
        Dictionary<string, long> expected = ServoPressRegisterCatalog.All
            .Where(d => categories is null || categories.Contains(d.Category))
            .ToDictionary(d => d.Code, d => section.GetPressValue(d.Code), StringComparer.OrdinalIgnoreCase);
        ServoPressStationSection verify = ServoPressStationSection.CreateDefault();
        IReadOnlyList<string> errors = await ReadDeviceSettingsAsync(transport, verify, categories, cancellationToken).ConfigureAwait(false);
        List<string> mismatches = [.. errors];
        foreach ((string code, long value) in expected)
        {
            if (verify.GetPressValue(code) != value)
            {
                mismatches.Add($"{code} 回读不一致：期望 {value}，实际 {verify.GetPressValue(code)}");
            }
        }
        return mismatches;
    }

    // ========================================================================
    // 步序读取/写入
    // ========================================================================

    /// <summary>从压机读取第 stepNumber 步（读 50 寄存器，按字段模板解码；保留位忽略）。</summary>
    public async Task<ServoPressStep> ReadStepAsync(IServoPressTransport transport, int stepNumber, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        int clamped = Math.Clamp(stepNumber, 1, ServoPressPlcAddresses.MaxSteps);
        ushort[] block = await transport.ReadHoldingRegistersAsync(
            ServoPressPlcAddresses.StepBaseAddress(clamped),
            ServoPressPlcAddresses.StepRegisterSpan,
            ServoPressRequestPriority.Low,
            cancellationToken).ConfigureAwait(false);
        ServoPressStep step = new() { StepSortNumber = clamped };
        foreach ((int offset, int length) in ServoPressRegisterCatalog.StepWriteSegments)
        {
            DecodeStepSegment(step, offset, block.AsSpan(offset, length));
        }
        return step;
    }

    /// <summary>下发档案步序（6 段/步块写；未变步序跳过）+ 确保触发模式寄存器与软件模式一致。</summary>
    public async Task<ServoPressDownloadReport> WriteAsync(
        IServoPressTransport transport,
        ServoPressStationSection station,
        ServoPressProfileSection? profile,
        IProgress<ServoPressDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(station);
        station.Normalize();
        IReadOnlyList<ServoPressStep> steps = profile?.OrderedSteps ?? [];
        List<string> errors = [];
        int writtenRegisters = 0;
        int skipped = 0;
        int stepCount = 0;
        int total = Math.Max(1, steps.Count + 2);
        int completed = 0;

        // 1) 触发模式与 G0-02/G0-03 联动（必须每次确认）
        try
        {
            (ushort g0_02, ushort g0_03) = station.TriggerMode switch
            {
                ServoPressTriggerMode.Software => ((ushort)1, (ushort)0),
                ServoPressTriggerMode.Hybrid => ((ushort)2, (ushort)station.GetPressInt("G0-03")),
                _ => ((ushort)0, (ushort)station.GetPressInt("G0-03")),
            };
            await transport.WriteHoldingRegistersAsync(32770, [g0_02], ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
            await transport.WriteHoldingRegistersAsync(32771, [g0_03], ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
            writtenRegisters += 2;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            errors.Add($"写入触发模式失败：{ex.Message}");
        }
        completed++;
        progress?.Report(new ServoPressDownloadProgress(completed, total, "触发模式"));

        // 2) 步序文档字段（6 段合并写）
        foreach (ServoPressStep step in steps)
        {
            string signature = StepSignature(step);
            if (_lastStepSignatures.TryGetValue(step.StepSortNumber, out string? prev) && prev == signature)
            {
                skipped += ServoPressRegisterCatalog.StepWriteRegisterCount;
                completed++;
                progress?.Report(new ServoPressDownloadProgress(completed, total, $"步序 {step.StepSortNumber}（未变跳过）"));
                continue;
            }

            try
            {
                foreach ((int offset, int length) in ServoPressRegisterCatalog.StepWriteSegments)
                {
                    ushort[] values = EncodeStepSegment(step, offset, length);
                    await transport.WriteHoldingRegistersAsync(
                        ServoPressPlcAddresses.StepAddress(step.StepSortNumber, offset),
                        values,
                        ServoPressRequestPriority.High,
                        cancellationToken).ConfigureAwait(false);
                    writtenRegisters += values.Length;
                }
                _lastStepSignatures[step.StepSortNumber] = signature;
                stepCount++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"写入步序 {step.StepSortNumber} 失败：{ex.Message}");
            }

            completed++;
            progress?.Report(new ServoPressDownloadProgress(completed, total, $"步序 {step.StepSortNumber}"));
        }

        // 3) 完成阶段（不自动清报警/使能/触发；由武装/操作员显式执行）
        completed = total;
        progress?.Report(new ServoPressDownloadProgress(completed, total, "步序下发完成"));

        string? critical = errors.Count > 0 ? errors[0] : null;
        ServoPressDownloadReport report = new(stepCount, writtenRegisters, skipped, errors, critical);
        LastReport = report;
        AppLogger.Info(
            $"[ServoPress] 步序下发完成：步序 {stepCount}/{steps.Count}，写入 {writtenRegisters} 个寄存器，跳过 {skipped}，错误 {errors.Count}",
            "ServoPress", category: LogCategory.Test);
        return report;
    }

    /// <summary>回读全部步序文档字段并比对（空=一致）。</summary>
    public async Task<IReadOnlyList<string>> VerifyStepsAsync(
        IServoPressTransport transport,
        ServoPressProfileSection profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<string> mismatches = [];
        foreach (ServoPressStep step in profile.OrderedSteps)
        {
            ServoPressStep actual = await ReadStepAsync(transport, step.StepSortNumber, cancellationToken).ConfigureAwait(false);
            foreach (ServoPressStepFieldDescriptor field in ServoPressRegisterCatalog.StepFields)
            {
                long expected = step.GetStepFieldValue(field.Offset);
                long got = actual.GetStepFieldValue(field.Offset);
                if (expected != got)
                {
                    mismatches.Add($"步序 {step.StepSortNumber} {field.DisplayName}：期望 {expected}，实际 {got}");
                }
            }
        }
        return mismatches;
    }
}
