// ============================================================================
//  文件：ServoPressSampler.cs
//  说明：伺服压机采样器（连续块读 + 正确单位解码 + 逐步/曲线缓冲）。
//        · 快照块 A：0x1500..0x1513 共 20 寄存器，一次 Modbus 0x03 事务；
//        · 曲线微块 C：0x1505..0x150A 共 6 寄存器（高曲线频率时补采）；
//        · 结果块 B：0x1514..0x1542 共 47 寄存器（结束稳态/步摘要）；
//        位置寄存器 0.01mm → mm，压力 kg，速度 0.1mm/s → mm/s，电压 mV。
// ============================================================================

using System.Diagnostics;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;

namespace AppFramework.Module.ServoPress.Runtime;

/// <summary>伺服压机采样器：块读解码 + 逐步切片 + 曲线原始点缓冲（线程安全）。</summary>
public sealed class ServoPressSampler
{
    private readonly object _gate = new();
    private readonly List<ServoPressStepSample> _stepSamples = [];
    private readonly List<ServoPressCurvePoint> _curvePoints = [];
    private readonly ServoPressSignalDebouncer _signalDebouncer = new();
    private ServoPressSnapshot _current = ServoPressSnapshot.Empty;
    private ServoPressStepSample? _openStep;
    private int _curvePointLimit = 200000;
    private bool _capturing;
    private bool _truncationWarned;
    private DateTime _lastSlowPollUtc = DateTime.MinValue;
    private long _captureStartTicks;

    public ServoPressSnapshot Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>交互信号防抖(ms)；默认 100ms，由设备设置段同步。</summary>
    public int SignalDebounceMs { get; set; } = 100;

    public IReadOnlyList<ServoPressStepSample> StepSamples
    {
        get { lock (_gate) return [.. _stepSamples]; }
    }

    public int CurvePointCount
    {
        get { lock (_gate) return _curvePoints.Count; }
    }

    public void Reset(int curvePointLimit)
    {
        lock (_gate)
        {
            _stepSamples.Clear();
            _curvePoints.Clear();
            _openStep = null;
            _current = ServoPressSnapshot.Empty;
            _signalDebouncer.Reset();
            _capturing = false;
            _truncationWarned = false;
            _lastSlowPollUtc = DateTime.MinValue;
            _curvePointLimit = curvePointLimit > 0 ? curvePointLimit : 200000;
        }
    }

    public void BeginCapture()
    {
        lock (_gate)
        {
            _capturing = true;
            _openStep = null;
            _captureStartTicks = Stopwatch.GetTimestamp();
        }
    }

    public void EndCapture()
    {
        lock (_gate)
        {
            _openStep?.Close();
            _openStep = null;
            _capturing = false;
        }
    }

    public bool ShouldPollSlow(int intervalMs)
    {
        lock (_gate)
        {
            return (DateTime.UtcNow - _lastSlowPollUtc).TotalMilliseconds >= Math.Max(50, intervalMs);
        }
    }

    // ---- 解码（public static 便于单测） ----

    /// <summary>解码快照块 A（0x1500..0x1513，20 寄存器）。</summary>
    public static ServoPressSnapshot DecodeSnapshotBlock(ReadOnlySpan<ushort> regs)
    {
        if (regs.Length < ServoPressPlcAddresses.SnapshotBlockLength)
        {
            throw new ArgumentException($"快照块需要 {ServoPressPlcAddresses.SnapshotBlockLength} 个寄存器，实际 {regs.Length}", nameof(regs));
        }

        return new ServoPressSnapshot
        {
            EnableState = regs[0],
            State = regs[1],
            CurrentStep = regs[2],
            TriggerWindow = regs[3],
            NgCode = regs[4],
            PositionMm = (int)ServoPressRtuCodecBridge.Int32(regs[5], regs[6]) / 100.0,
            PressureKg = (int)ServoPressRtuCodecBridge.Int32(regs[7], regs[8]),
            VoltageMv = unchecked((short)regs[9]),
            SpeedMmPerSec = unchecked((short)regs[10]) / 10.0,
            InflectionPositionMm = (int)ServoPressRtuCodecBridge.Int32(regs[11], regs[12]) / 100.0,
            InflectionPressureKg = (int)ServoPressRtuCodecBridge.Int32(regs[13], regs[14]),
            InputPortBits = regs[15],
            OutputPortBits = regs[16],
            FunctionInputBits = regs[17],
            OutputFunctionPortBits = regs[18],
            OutputFunctionStateBits = regs[19],
            SampledAt = DateTime.Now,
            SampledAtLocal = DateTimeOffset.Now,
        };
    }

    /// <summary>把结果块 B（0x1514..0x1542，47 寄存器）解码合并到快照。</summary>
    public static ServoPressSnapshot ApplyResultBlock(ServoPressSnapshot baseSnapshot, ReadOnlySpan<ushort> regs)
    {
        if (regs.Length < ServoPressPlcAddresses.ResultBlockLength)
        {
            throw new ArgumentException($"结果块需要 {ServoPressPlcAddresses.ResultBlockLength} 个寄存器，实际 {regs.Length}", nameof(regs));
        }

        int[] faults = new int[10];
        for (int i = 0; i < 10; i++)
        {
            faults[i] = regs[31 + i];
        }

        ulong completeBits = 0;
        for (int i = 0; i < 4; i++)
        {
            completeBits |= (ulong)regs[41 + i] << (16 * i);
        }

        return baseSnapshot with
        {
            EndPositionMm = (int)ServoPressRtuCodecBridge.Int32(regs[0], regs[1]) / 100.0,
            EndPressureKg = (int)ServoPressRtuCodecBridge.Int32(regs[2], regs[3]),
            MaxPositionMm = (int)ServoPressRtuCodecBridge.Int32(regs[4], regs[5]) / 100.0,
            MaxPressureKg = (int)ServoPressRtuCodecBridge.Int32(regs[6], regs[7]),
            PeakTorquePercent = unchecked((short)regs[8]),
            TaskDurationMs = CombineTimeMs(regs[9], regs[10], regs[11], regs[12]),
            StepEndPositionMm = (int)ServoPressRtuCodecBridge.Int32(regs[13], regs[14]) / 100.0,
            StepEndPressureKg = (int)ServoPressRtuCodecBridge.Int32(regs[15], regs[16]),
            StepMaxPositionMm = (int)ServoPressRtuCodecBridge.Int32(regs[17], regs[18]) / 100.0,
            StepMaxPressureKg = (int)ServoPressRtuCodecBridge.Int32(regs[19], regs[20]),
            StepPeakTorquePercent = unchecked((short)regs[21]),
            StepDurationMs = CombineTimeMs(regs[22], regs[23], regs[24], regs[25]),
            StepRemainingMs = CombineTimeMs(regs[26], regs[27], regs[28], regs[29]),
            CurveCaptureSignal = regs[30],
            HistoryFaultCodes = faults,
            StepCompleteBitmap = completeBits,
            SoftwareEnableState = regs[45],
            CurveCaptureDownSignal = regs[46],
            ResultBlockFresh = true,
        };
    }

    private static long CombineTimeMs(ushort h, ushort min, ushort s, ushort ms) =>
        (long)h * 3600000L + (long)min * 60000L + (long)s * 1000L + ms;

    /// <summary>解码外部光栅尺脉冲（U5-90..93，int64，低字在前：字0/1=低 32 位，字2/3=高 32 位）。</summary>
    public static long DecodeRasterPulse(ReadOnlySpan<ushort> regs)
    {
        if (regs.Length < ServoPressPlcAddresses.RasterPulseLength)
        {
            throw new ArgumentException($"光栅脉冲需要 {ServoPressPlcAddresses.RasterPulseLength} 个寄存器，实际 {regs.Length}", nameof(regs));
        }

        return (uint)ServoPressRtuCodecBridge.Int32(regs[0], regs[1])
            | ((long)(uint)ServoPressRtuCodecBridge.Int32(regs[2], regs[3]) << 32);
    }

    // ---- 块采样 ----

    /// <summary>读快照块 A（20 寄存器，一次块读）并补读光栅脉冲（U5-90..93），更新当前快照/曲线。</summary>
    public async Task<ServoPressSnapshot> PollSnapshotAsync(IServoPressTransport transport, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ushort[] regs = await transport.ReadHoldingRegistersAsync(
            ServoPressPlcAddresses.SnapshotBlockStart,
            ServoPressPlcAddresses.SnapshotBlockLength,
            ServoPressRequestPriority.Normal,
            cancellationToken).ConfigureAwait(false);
        ServoPressSnapshot decoded = DecodeSnapshotBlock(regs);

        // 光栅尺脉冲（U5-90..93）在快照块 A 之外：单独补读一次；失败只保留旧值，不阻断快照更新
        long? rasterPulse = null;
        try
        {
            ushort[] pulseRegs = await transport.ReadHoldingRegistersAsync(
                ServoPressPlcAddresses.RasterPulseRegister,
                ServoPressPlcAddresses.RasterPulseLength,
                ServoPressRequestPriority.Normal,
                cancellationToken).ConfigureAwait(false);
            rasterPulse = DecodeRasterPulse(pulseRegs);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        lock (_gate)
        {
            // 保留最近一次结果块字段（快照块不含结果区）
            decoded = decoded with
            {
                EndPositionMm = _current.EndPositionMm,
                EndPressureKg = _current.EndPressureKg,
                MaxPositionMm = _current.MaxPositionMm,
                MaxPressureKg = _current.MaxPressureKg,
                PeakTorquePercent = _current.PeakTorquePercent,
                TaskDurationMs = _current.TaskDurationMs,
                StepEndPositionMm = _current.StepEndPositionMm,
                StepEndPressureKg = _current.StepEndPressureKg,
                StepMaxPositionMm = _current.StepMaxPositionMm,
                StepMaxPressureKg = _current.StepMaxPressureKg,
                StepPeakTorquePercent = _current.StepPeakTorquePercent,
                StepDurationMs = _current.StepDurationMs,
                StepRemainingMs = _current.StepRemainingMs,
                CurveCaptureSignal = _current.CurveCaptureSignal,
                HistoryFaultCodes = _current.HistoryFaultCodes,
                StepCompleteBitmap = _current.StepCompleteBitmap,
                SoftwareEnableState = _current.SoftwareEnableState,
                CurveCaptureDownSignal = _current.CurveCaptureDownSignal,
                ResultBlockFresh = _current.ResultBlockFresh,
                RasterPulse = rasterPulse ?? _current.RasterPulse,
            };
            decoded = _signalDebouncer.Apply(decoded, SignalDebounceMs, decoded.SampledAtLocal);
            _current = decoded;
            if (_capturing)
            {
                ObserveLocked(decoded.CurrentStep, decoded.PressureKg, decoded.PositionMm, decoded.SampledAtLocal);
            }
            return _current;
        }
    }

    /// <summary>读曲线微块 C（0x1505..0x150A，6 寄存器）并追加曲线点（步/状态沿用当前快照）。</summary>
    public async Task<ServoPressSnapshot> PollCurveAsync(IServoPressTransport transport, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ushort[] regs = await transport.ReadHoldingRegistersAsync(
            ServoPressPlcAddresses.CurveBlockStart,
            ServoPressPlcAddresses.CurveBlockLength,
            ServoPressRequestPriority.Normal,
            cancellationToken).ConfigureAwait(false);
        double positionMm = (int)ServoPressRtuCodecBridge.Int32(regs[0], regs[1]) / 100.0;
        double pressureKg = (int)ServoPressRtuCodecBridge.Int32(regs[2], regs[3]);
        short voltageMv = unchecked((short)regs[4]);
        double speedMmPerSec = unchecked((short)regs[5]) / 10.0;
        lock (_gate)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            _current = _current with
            {
                PositionMm = positionMm,
                PressureKg = pressureKg,
                VoltageMv = voltageMv,
                SpeedMmPerSec = speedMmPerSec,
                SampledAt = now.LocalDateTime,
                SampledAtLocal = now,
            };
            if (_capturing)
            {
                ObserveLocked(_current.CurrentStep, pressureKg, positionMm, now);
            }
            return _current;
        }
    }

    /// <summary>读结果块 B（47 寄存器）并合并到快照（结束稳态/步摘要/历史故障/步完成位）。</summary>
    public async Task<ServoPressSnapshot> PollResultAsync(IServoPressTransport transport, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ushort[] regs = await transport.ReadHoldingRegistersAsync(
            ServoPressPlcAddresses.ResultBlockStart,
            ServoPressPlcAddresses.ResultBlockLength,
            ServoPressRequestPriority.Normal,
            cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _current = ApplyResultBlock(_current, regs);
            _lastSlowPollUtc = DateTime.UtcNow;
            return _current;
        }
    }

    // ---- 兼容旧调用（新运行时用上面块方法） ----

    public Task<ServoPressSnapshot> PollFastAsync(IServoPressTransport plc, CancellationToken cancellationToken = default)
        => PollSnapshotAsync(plc, cancellationToken);

    public Task<ServoPressSnapshot> PollSlowAsync(IServoPressTransport plc, CancellationToken cancellationToken = default)
        => PollResultAsync(plc, cancellationToken);

    // ---- 曲线/步序数据 ----

    /// <summary>曲线快照（X=位置 mm，Y=压力 kg）。</summary>
    public (double[] X, double[] Y) GetCurveSnapshot()
    {
        lock (_gate)
        {
            double[] x = new double[_curvePoints.Count];
            double[] y = new double[_curvePoints.Count];
            for (int i = 0; i < _curvePoints.Count; i++)
            {
                x[i] = _curvePoints[i].X;
                y[i] = _curvePoints[i].Y;
            }
            return (x, y);
        }
    }

    /// <summary>曲线数据（含相对时间 ms，供数据链/结果持久化）。</summary>
    public CurveData GetCurveData()
    {
        lock (_gate)
        {
            double[] x = new double[_curvePoints.Count];
            double[] y = new double[_curvePoints.Count];
            double[] t = new double[_curvePoints.Count];
            for (int i = 0; i < _curvePoints.Count; i++)
            {
                x[i] = _curvePoints[i].X;
                y[i] = _curvePoints[i].Y;
                t[i] = _curvePoints[i].TimeMs;
            }
            return new CurveData(x, y, t);
        }
    }

    private void ObserveLocked(int step, double pressureKg, double positionMm, DateTimeOffset sampledAt)
    {
        if (_curvePoints.Count >= _curvePointLimit)
        {
            _curvePoints.RemoveAt(0);
            if (!_truncationWarned)
            {
                _truncationWarned = true;
                AppLogger.Warn($"曲线原始点达到上限 {_curvePointLimit}，后续丢弃最早采样点（本轮曲线尾部仍完整）", "ServoPress", category: LogCategory.Test);
            }
        }

        double relativeMs = _captureStartTicks > 0
            ? (Stopwatch.GetTimestamp() - _captureStartTicks) * 1000.0 / Stopwatch.Frequency
            : 0;
        _curvePoints.Add(new ServoPressCurvePoint(positionMm, pressureKg, relativeMs, sampledAt.LocalDateTime));

        if (step <= 0)
        {
            return;
        }

        if (_openStep is null || _openStep.StepNumber != step)
        {
            _openStep?.Close();
            _openStep = new ServoPressStepSample { StepNumber = step };
            _stepSamples.Add(_openStep);
        }

        _openStep.Observe(pressureKg, positionMm);
    }
}

/// <summary>模块内 32 位字序组合（避免循环引用硬件层编码器；低字在前）。</summary>
internal static class ServoPressRtuCodecBridge
{
    public static long Int32(ushort low, ushort high) => unchecked((int)((uint)low | ((uint)high << 16)));
}
