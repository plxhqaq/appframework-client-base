// ============================================================================
//  文件：ServoPressSampler.cs
//  说明：伺服压机采样器（每工位一份，线程安全）。
//        RTU 串行瓶颈下的双档轮询：
//          · 快档（默认 100ms）：伺服状态 5377、当前步序 5378、当前压力 5383、当前位置 5381；
//          · 慢档（默认 500ms）：故障码 5380、实时电压 5385、当前速度 5386、
//            光栅脉冲 5466、曲线采集信号 5426、历史故障 5427、终点/最大压力等结果字。
//        每次采样把两档数据合并成不可变快照（快档只刷新快字段，慢字段沿用上次值），
//        并按「当前步序」变化逐步切片：结算上一步（最大压力/结束位置/耗时）后开新步；
//        同时把 (位置, 压力) 原始点写入曲线环形缓冲（超上限丢弃最早点并记一次 Warn）。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;

namespace AppFramework.Module.ServoPress.Runtime;

/// <summary>
/// 伺服压机采样器：双档轮询 + 逐步切片 + 曲线原始点缓冲。
/// 状态机在 Running 驻留期间循环调用 <see cref="PollFastAsync"/>（慢档由
/// <see cref="ShouldPollSlow"/> 判定到期后调用 <see cref="PollSlowAsync"/>）。
/// </summary>
public sealed class ServoPressSampler
{
    private readonly object _gate = new();
    private readonly List<ServoPressStepSample> _stepSamples = [];
    private readonly List<ServoPressCurvePoint> _curvePoints = [];

    private ServoPressSnapshot _current = ServoPressSnapshot.Empty;
    private ServoPressStepSample? _openStep;
    private int _curvePointLimit = 200000;
    private bool _capturing;
    private bool _truncationWarned;
    private DateTime _lastSlowPollUtc = DateTime.MinValue;

    /// <summary>当前快照（无采样时为 <see cref="ServoPressSnapshot.Empty"/>）</summary>
    public ServoPressSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>逐步切片快照（按出现顺序；最后一步可能仍在进行中）</summary>
    public IReadOnlyList<ServoPressStepSample> StepSamples
    {
        get
        {
            lock (_gate)
            {
                return [.. _stepSamples];
            }
        }
    }

    /// <summary>曲线原始点数</summary>
    public int CurvePointCount
    {
        get
        {
            lock (_gate)
            {
                return _curvePoints.Count;
            }
        }
    }

    /// <summary>重置采样状态（新一轮测试开始时调用）</summary>
    /// <param name="curvePointLimit">曲线点上限（&lt;= 0 时按 200000）</param>
    public void Reset(int curvePointLimit)
    {
        lock (_gate)
        {
            _stepSamples.Clear();
            _curvePoints.Clear();
            _openStep = null;
            _current = ServoPressSnapshot.Empty;
            _capturing = false;
            _truncationWarned = false;
            _lastSlowPollUtc = DateTime.MinValue;
            _curvePointLimit = curvePointLimit > 0 ? curvePointLimit : 200000;
        }
    }

    /// <summary>开始逐步切片与曲线采集（进入 Running 时调用）</summary>
    public void BeginCapture()
    {
        lock (_gate)
        {
            _capturing = true;
            _openStep = null;
        }
    }

    /// <summary>结束采集：封存当前步（离开 Running 时调用）</summary>
    public void EndCapture()
    {
        lock (_gate)
        {
            _openStep?.Close();
            _openStep = null;
            _capturing = false;
        }
    }

    /// <summary>慢档是否到期（由 <paramref name="intervalMs"/> 决定；首次总为 true）</summary>
    /// <param name="intervalMs">慢档间隔（ms）</param>
    public bool ShouldPollSlow(int intervalMs)
    {
        lock (_gate)
        {
            return (DateTime.UtcNow - _lastSlowPollUtc).TotalMilliseconds >= Math.Max(50, intervalMs);
        }
    }

    /// <summary>
    /// 快档采样：状态/步序（一次多地址读）+ 压力/位置（32 位各一次读），合并慢字段后
    /// 产出新快照，并按步序变化切片、追加曲线点。
    /// </summary>
    /// <param name="plc">工位 PLC 客户端</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task<ServoPressSnapshot> PollFastAsync(IServoPressTransport plc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plc);

        // 状态/步序/三个结果信号一次多地址读（RTU 串行下尽可能合并事务）
        IReadOnlyDictionary<string, object> flags = await plc.ReadManyAsync(
            [
                ServoPressPlcAddresses.ServoState,
                ServoPressPlcAddresses.CurrentStep,
                ServoPressPlcAddresses.ActionCompleteSignal,
                ServoPressPlcAddresses.ResultOkSignal,
                ServoPressPlcAddresses.ResultNgSignal,
            ],
            cancellationToken).ConfigureAwait(false);

        int state = ToInt(flags, ServoPressPlcAddresses.ServoState);
        int step = ToInt(flags, ServoPressPlcAddresses.CurrentStep);
        int pressure = await plc.ReadAsync<int>(ServoPressPlcAddresses.CurrentPressure, cancellationToken).ConfigureAwait(false);
        int position = await plc.ReadAsync<int>(ServoPressPlcAddresses.CurrentPosition, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            ServoPressSnapshot previous = _current;
            _current = previous with
            {
                State = state,
                CurrentStep = step,
                PressureRaw = pressure,
                PositionRaw = position,
                ActionCompleteSignal = ToInt(flags, ServoPressPlcAddresses.ActionCompleteSignal),
                OkSignal = ToInt(flags, ServoPressPlcAddresses.ResultOkSignal),
                NgSignal = ToInt(flags, ServoPressPlcAddresses.ResultNgSignal),
                SampledAt = DateTime.Now,
            };

            if (_capturing)
            {
                ObserveLocked(step, pressure, position);
            }

            return _current;
        }
    }

    /// <summary>
    /// 慢档采样：故障码/电压/速度/采集信号/历史故障（一次多地址读）+ 光栅脉冲（64 位）
    /// + 终点/最大压力结果字，合并进当前快照（快字段保持最近一次快档值）。
    /// </summary>
    /// <param name="plc">工位 PLC 客户端</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task<ServoPressSnapshot> PollSlowAsync(IServoPressTransport plc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plc);

        IReadOnlyDictionary<string, object> regs = await plc.ReadManyAsync(
            [
                ServoPressPlcAddresses.FaultCode,
                ServoPressPlcAddresses.RealTimeVoltage,
                ServoPressPlcAddresses.CurrentSpeed,
                ServoPressPlcAddresses.CurveAcquisitionSignal,
                ServoPressPlcAddresses.HistoryFaultCode,
                ServoPressPlcAddresses.ServoEnable,
                ServoPressPlcAddresses.DigitalInput,
                ServoPressPlcAddresses.DigitalOutput,
                ServoPressPlcAddresses.FunctionInput,
            ],
            cancellationToken).ConfigureAwait(false);

        long rasterPulse = await plc.ReadAsync<long>(ServoPressPlcAddresses.RasterRulerPulse, cancellationToken).ConfigureAwait(false);
        int endPressure = await plc.ReadAsync<int>(ServoPressPlcAddresses.EndPressure, cancellationToken).ConfigureAwait(false);
        int endPressurePosition = await plc.ReadAsync<int>(ServoPressPlcAddresses.EndPressurePosition, cancellationToken).ConfigureAwait(false);
        int maxPressure = await plc.ReadAsync<int>(ServoPressPlcAddresses.MaxPressure, cancellationToken).ConfigureAwait(false);
        int maxPressurePosition = await plc.ReadAsync<int>(ServoPressPlcAddresses.MaxPressurePosition, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            _current = _current with
            {
                FaultCode = ToInt(regs, ServoPressPlcAddresses.FaultCode),
                VoltageRaw = (short)ToInt(regs, ServoPressPlcAddresses.RealTimeVoltage),
                SpeedRaw = (short)ToInt(regs, ServoPressPlcAddresses.CurrentSpeed),
                CurveSignal = ToInt(regs, ServoPressPlcAddresses.CurveAcquisitionSignal),
                HistoryFaultCode = ToInt(regs, ServoPressPlcAddresses.HistoryFaultCode),
                RasterPulse = rasterPulse,
                ServoEnableState = ToInt(regs, ServoPressPlcAddresses.ServoEnable),
                DigitalInput = ToInt(regs, ServoPressPlcAddresses.DigitalInput),
                DigitalOutput = ToInt(regs, ServoPressPlcAddresses.DigitalOutput),
                FunctionInput = ToInt(regs, ServoPressPlcAddresses.FunctionInput),
                EndPressureRaw = endPressure,
                EndPressurePositionRaw = endPressurePosition,
                MaxPressureRaw = maxPressure,
                MaxPressurePositionRaw = maxPressurePosition,
                SampledAt = DateTime.Now,
            };
            _lastSlowPollUtc = DateTime.UtcNow;
            return _current;
        }
    }

    /// <summary>
    /// 曲线原始点快照（X = 位置 mm、Y = 压力），供实时曲线显示与结果合成落库。
    /// </summary>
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

    /// <summary>
    /// 逐步切片 + 曲线点追加（锁内调用）：步序变化时封旧步开新步；
    /// 曲线点超上限时丢弃最早点（只 Warn 一次，避免刷屏）。
    /// </summary>
    private void ObserveLocked(int step, int pressure, int position)
    {
        // 曲线点：位置换算 mm，压力保留 PLC 定点原始值（与判定阈值同口径）
        if (_curvePoints.Count >= _curvePointLimit)
        {
            _curvePoints.RemoveAt(0);
            if (!_truncationWarned)
            {
                _truncationWarned = true;
                AppLogger.Warn(
                    $"曲线原始点达到上限 {_curvePointLimit}，后续丢弃最早采样点（本轮曲线尾部仍完整）",
                    "ServoPress", category: LogCategory.Test);
            }
        }

        _curvePoints.Add(new ServoPressCurvePoint(position / 1000.0, pressure, DateTime.Now));

        if (step <= 0)
        {
            // 未运行时（0）不切片，避免把待机噪声记成步骤
            return;
        }

        if (_openStep is null || _openStep.StepNumber != step)
        {
            _openStep?.Close();
            _openStep = new ServoPressStepSample { StepNumber = step };
            _stepSamples.Add(_openStep);
        }

        _openStep.Observe(pressure, position);
    }

    /// <summary>从多地址读结果里取整数值（缺失地址按 0；兼容 ushort/short/int/uint 装箱）</summary>
    private static int ToInt(IReadOnlyDictionary<string, object> values, string address) =>
        values.TryGetValue(address, out object? raw) && raw is not null
            ? raw switch
            {
                ushort u => u,
                short s => s,
                int i => i,
                uint ui => unchecked((int)ui),
                long l => unchecked((int)l),
                bool b => b ? 1 : 0,
                _ => Convert.ToInt32(raw),
            }
            : 0;
}
