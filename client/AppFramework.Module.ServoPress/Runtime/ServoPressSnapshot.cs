// ============================================================================
//  文件：ServoPressSnapshot.cs
//  说明：伺服压机实时镜像（快照块 A 0x1500..0x1513 + 结果块 B 0x1514..0x1542 解码）。
//        单位均按参数表口径换算为工程值：
//          位置 mm（寄存器 0.01mm）、压力 kg（寄存器 kgf）、速度 mm/s（寄存器 0.1mm/s）、
//          电压 mV、时间 ms（h/min/s/ms 组合）。
//        状态位/输出位/输入功能位定义见《250901 参数表》U5-15..U5-19。
// ============================================================================

namespace AppFramework.Module.ServoPress.Runtime;

/// <summary>压机实时镜像（不可变快照；每次采样产出新实例）。</summary>
public sealed record ServoPressSnapshot
{
    public int EnableState { get; init; }                    // U5-00
    public int State { get; init; }                         // U5-01 状态码
    public int CurrentStep { get; init; }                   // U5-02
    public int TriggerWindow { get; init; }                 // U5-03
    public int NgCode { get; init; }                        // U5-04 当前 NG/故障码
    public double PositionMm { get; init; }                 // U5-05/06 int32 0.01mm
    public double PressureKg { get; init; }                 // U5-07/08 int32 kg
    public short VoltageMv { get; init; }                   // U5-09 int16 mV
    public double SpeedMmPerSec { get; init; }              // U5-10 int16 0.1mm/s
    public double InflectionPositionMm { get; init; }       // U5-11/12
    public double InflectionPressureKg { get; init; }       // U5-13/14
    public int InputPortBits { get; init; }                 // U5-15 SI1..SI12
    public int OutputPortBits { get; init; }                // U5-16 SO1..SO8
    public int FunctionInputBits { get; init; }             // U5-17 输入功能状态
    public int OutputFunctionPortBits { get; init; }        // U5-18 输出功能端口状态
    public int OutputFunctionStateBits { get; init; }       // U5-19 输出功能信号状态

    // ---- 结果块 B（0x1514..0x1542） ----
    public double EndPositionMm { get; init; }              // U5-20/21 本次结束位置
    public double EndPressureKg { get; init; }              // U5-22/23 本次结束压力（最后压力）
    public double MaxPositionMm { get; init; }              // U5-24/25 本次最大位置
    public double MaxPressureKg { get; init; }              // U5-26/27 本次峰值压力（最大压力）
    public int PeakTorquePercent { get; init; }             // U5-28
    public long TaskDurationMs { get; init; }               // U5-29..32
    public double StepEndPositionMm { get; init; }          // U5-33/34
    public double StepEndPressureKg { get; init; }          // U5-35/36
    public double StepMaxPositionMm { get; init; }          // U5-37/38
    public double StepMaxPressureKg { get; init; }          // U5-39/40
    public int StepPeakTorquePercent { get; init; }         // U5-41
    public long StepDurationMs { get; init; }               // U5-42..45
    public long StepRemainingMs { get; init; }              // U5-46..49
    public int CurveCaptureSignal { get; init; }            // U5-50
    public IReadOnlyList<int> HistoryFaultCodes { get; init; } = []; // U5-51..60
    public ulong StepCompleteBitmap { get; init; }          // U5-61..64
    public int SoftwareEnableState { get; init; }           // U5-65
    public int CurveCaptureDownSignal { get; init; }        // U5-66
    public long RasterPulse { get; init; }                  // U5-90..93 外部光栅尺脉冲 int64

    public DateTime SampledAt { get; init; } = DateTime.MinValue; // 本地采样时刻
    public DateTimeOffset SampledAtLocal { get; init; } = DateTimeOffset.MinValue; // 高精度采样时刻
    public bool ResultBlockFresh { get; init; }

    public static ServoPressSnapshot Empty { get; } = new();

    public bool HasData => SampledAt != DateTime.MinValue || SampledAtLocal != DateTimeOffset.MinValue;

    // ---- 输出功能状态位（U5-19） ----
    public bool IsAlarmOutput => (OutputFunctionStateBits & (1 << 0)) != 0;
    public bool IsActionComplete => (OutputFunctionStateBits & (1 << 1)) != 0;
    public bool IsOkSignal => (OutputFunctionStateBits & (1 << 2)) != 0;
    public bool IsNgSignal => (OutputFunctionStateBits & (1 << 3)) != 0;
    public bool IsBusy => (OutputFunctionStateBits & (1 << 4)) != 0;
    public bool IsAlarmLamp => (OutputFunctionStateBits & (1 << 5)) != 0;
    public bool IsHomeComplete => (OutputFunctionStateBits & (1 << 6)) != 0;
    public bool IsEnabledFeedback => (OutputFunctionStateBits & (1 << 7)) != 0;
    public bool IsManualModeFeedback => (OutputFunctionStateBits & (1 << 8)) != 0;
    public bool IsZeroFeedback => (OutputFunctionStateBits & (1 << 9)) != 0;
    public bool IsReady => (OutputFunctionStateBits & (1 << 10)) != 0;
    public bool IsCommEnableState => (OutputFunctionStateBits & (1 << 11)) != 0;
    public bool IsIoEnableState => (OutputFunctionStateBits & (1 << 12)) != 0;
    public bool IsPaused => (OutputFunctionStateBits & (1 << 13)) != 0;

    // ---- 输入功能状态位（U5-17） ----
    public bool IsEnableInput => (FunctionInputBits & (1 << 0)) != 0;
    public bool IsStartInput => (FunctionInputBits & (1 << 1)) != 0;
    public bool IsPauseInput => (FunctionInputBits & (1 << 2)) != 0;
    public bool IsEmergencyStopInput => (FunctionInputBits & (1 << 3)) != 0;
    public bool IsResetHomeInput => (FunctionInputBits & (1 << 4)) != 0;
    public bool IsAutoManualSwitchInput => (FunctionInputBits & (1 << 5)) != 0;
    public bool IsJogDownInput => (FunctionInputBits & (1 << 6)) != 0;
    public bool IsJogUpInput => (FunctionInputBits & (1 << 7)) != 0;
    public bool IsLightCurtainInput => (FunctionInputBits & (1 << 8)) != 0;
    public bool IsOriginInput => (FunctionInputBits & (1 << 9)) != 0;
    public bool IsUpperLimitInput => (FunctionInputBits & (1 << 10)) != 0;
    public bool IsLowerLimitInput => (FunctionInputBits & (1 << 11)) != 0;
    public bool IsAlarmClearInput => (FunctionInputBits & (1 << 12)) != 0;
    public bool IsMaterialInspectionInput => (FunctionInputBits & (1 << 13)) != 0;

    /// <summary>取功能输入状态某一位（0..13）。</summary>
    public bool GetFunctionInputBit(int bit) => bit is >= 0 and <= 13 && (FunctionInputBits & (1 << bit)) != 0;

    /// <summary>取物理输入端子状态（SI1..SI12，参数 1..12）。</summary>
    public bool GetRawInputTerminal(int terminal) => terminal is >= 1 and <= 12 && (InputPortBits & (1 << (terminal - 1))) != 0;

    /// <summary>取步序完成位（1..64）。</summary>
    public bool IsStepComplete(int stepNumber) => stepNumber is >= 1 and <= 64 && (StepCompleteBitmap & (1UL << (stepNumber - 1))) != 0;

    /// <summary>是否处于产品 NG 状态。</summary>
    public bool IsProductNg => State == (int)Models.ServoDriverState.ProductNg || IsNgSignal;

    /// <summary>是否处于设备/安全异常状态（急停/光幕/伺服故障/暂停）。</summary>
    public bool IsFaultState => State is (int)Models.ServoDriverState.EmergencyStop
        or (int)Models.ServoDriverState.LightCurtainTrigger
        or (int)Models.ServoDriverState.ServoError
        or (int)Models.ServoDriverState.Pause;

    /// <summary>是否自动待机可触发。</summary>
    public bool IsAutoStandby => State == (int)Models.ServoDriverState.StandbyAuto;

    // ---- 兼容旧字段名（UI/测试迁移期使用；语义已修正为工程值/状态位） ----
    public string ServoEnableState => EnableState.ToString();
    public int FaultCode => NgCode;
    public int CurveSignal => CurveCaptureSignal;
    public int DigitalInput => InputPortBits;
    public int DigitalOutput => OutputPortBits;
    public int FunctionInput => FunctionInputBits;
    public int ActionCompleteSignal => IsActionComplete ? 1 : 0;
    public int OkSignal => IsOkSignal ? 1 : 0;
    public int NgSignal => IsNgSignal ? 1 : 0;
    public int HistoryFaultCode => HistoryFaultCodes.Count > 0 ? HistoryFaultCodes[0] : 0;
    public int MaxPressureRaw => (int)Math.Round(MaxPressureKg);
    public int EndPressureRaw => (int)Math.Round(EndPressureKg);
    public int PressureRaw => (int)Math.Round(PressureKg);
    public double VoltageV => VoltageMv / 1000.0;
}

/// <summary>按步序切片的运行期统计（用于步摘要/诊断；最终结果由数据链稳态输入判定）。</summary>
public sealed class ServoPressStepSample
{
    public required int StepNumber { get; init; }
    public double MaxPressureKg { get; private set; } = double.MinValue;
    public double MaxPressurePositionMm { get; private set; }
    public double EndPressureKg { get; private set; }
    public double EndPositionMm { get; private set; }
    public DateTime StartedAt { get; init; } = DateTime.Now;
    public DateTime? FinishedAt { get; private set; }
    public int SampleCount { get; private set; }
    public double ElapsedMs => ((FinishedAt ?? DateTime.Now) - StartedAt).TotalMilliseconds;
    public bool IsClosed => FinishedAt.HasValue;

    public void Observe(double pressureKg, double positionMm)
    {
        if (pressureKg > MaxPressureKg)
        {
            MaxPressureKg = pressureKg;
            MaxPressurePositionMm = positionMm;
        }
        EndPressureKg = pressureKg;
        EndPositionMm = positionMm;
        SampleCount++;
    }

    public void Close()
    {
        if (!FinishedAt.HasValue)
        {
            FinishedAt = DateTime.Now;
        }
    }
}

/// <summary>曲线原始点（X=位置 mm，Y=压力 kg，T=相对起点 ms）。</summary>
public readonly record struct ServoPressCurvePoint(double X, double Y, double TimeMs, DateTime SampledAt);
