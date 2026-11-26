// ============================================================================
//  文件：ServoPressSnapshot.cs
//  说明：伺服压机采样快照与逐步切片模型。
//        · ServoPressSnapshot：一次采样得到的 PLC 实时镜像（状态/步序/压力/位置/…）；
//          压力与位置保留 PLC 原始定点值（判定阈值同为定点，比较口径一致），
//          需要工程值时经 PositionMm / VoltageV 换算（位置 0.001mm、电压 0.001V）。
//        · ServoPressStepSample：按「当前步序」切片的逐步统计（该步最大压力及其位置、
//          步结束位置/压力、耗时），结果合成器据此逐项产出测试项。
//        · ServoPressCurvePoint：曲线原始点（X = 位置 mm，Y = 压力，T = 采样时刻）。
// ============================================================================

namespace AppFramework.Module.ServoPress.Runtime;

/// <summary>PLC 实时镜像快照（不可变；每次采样产出一个新实例）</summary>
/// <param name="State">伺服状态字（5377）</param>
/// <param name="CurrentStep">当前步序号（5378；0 = 未运行）</param>
/// <param name="PressureRaw">当前压力（5383，PLC 定点原始值）</param>
/// <param name="PositionRaw">当前位置（5381，0.001mm 定点原始值）</param>
/// <param name="FaultCode">当前故障码（5380）</param>
/// <param name="VoltageRaw">实时电压（5385，0.001V 定点）</param>
/// <param name="SpeedRaw">当前速度（5386）</param>
/// <param name="RasterPulse">光栅尺脉冲（5466）</param>
/// <param name="CurveSignal">曲线采集信号（5426）</param>
/// <param name="DigitalInput">数字输入位（5391）</param>
/// <param name="DigitalOutput">数字输出位（5392）</param>
/// <param name="FunctionInput">功能输入位（5393）</param>
/// <param name="EndPressureRaw">终点压力（5398）</param>
/// <param name="EndPressurePositionRaw">终点压力对应位置（5396）</param>
/// <param name="MaxPressureRaw">最大压力（5402）</param>
/// <param name="MaxPressurePositionRaw">最大压力对应位置（5400）</param>
/// <param name="HistoryFaultCode">历史故障码（5427）</param>
/// <param name="ServoEnableState">压机使能状态（5376）</param>
/// <param name="ActionCompleteSignal">动作完成信号（1380，P5-100）</param>
/// <param name="OkSignal">测试 OK 信号（1381，P5-101）</param>
/// <param name="NgSignal">测试 NG 信号（1382，P5-102）</param>
/// <param name="SampledAt">采样时刻（本地时间）</param>
public sealed record ServoPressSnapshot(
    int State,
    int CurrentStep,
    int PressureRaw,
    int PositionRaw,
    int FaultCode,
    short VoltageRaw,
    short SpeedRaw,
    long RasterPulse,
    int CurveSignal,
    int DigitalInput,
    int DigitalOutput,
    int FunctionInput,
    int EndPressureRaw,
    int EndPressurePositionRaw,
    int MaxPressureRaw,
    int MaxPressurePositionRaw,
    int HistoryFaultCode,
    int ServoEnableState,
    int ActionCompleteSignal,
    int OkSignal,
    int NgSignal,
    DateTime SampledAt)
{
    /// <summary>占位快照（尚未采样/已重置）</summary>
    public static ServoPressSnapshot Empty { get; } = new(
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, DateTime.MinValue);

    /// <summary>当前位置（mm，PLC 定点 0.001mm 换算）</summary>
    public double PositionMm => PositionRaw / 1000.0;

    /// <summary>终点压力对应位置（mm）</summary>
    public double EndPressurePositionMm => EndPressurePositionRaw / 1000.0;

    /// <summary>最大压力对应位置（mm）</summary>
    public double MaxPressurePositionMm => MaxPressurePositionRaw / 1000.0;

    /// <summary>实时电压（V）</summary>
    public double VoltageV => VoltageRaw / 1000.0;

    /// <summary>是否已产生有效采样</summary>
    public bool HasData => SampledAt != DateTime.MinValue;
}

/// <summary>按步序切片的统计结果（一步一份，结果合成器逐项消费）</summary>
public sealed class ServoPressStepSample
{
    /// <summary>步序号（1..64，PLC H 区任务序号）</summary>
    public required int StepNumber { get; init; }

    /// <summary>该步采集到的最大压力（PLC 定点原始值）</summary>
    public int MaxPressureRaw { get; private set; } = int.MinValue;

    /// <summary>该步最大压力出现时的位置（0.001mm 定点）</summary>
    public int MaxPressurePositionRaw { get; private set; }

    /// <summary>该步结束时的位置（0.001mm 定点）</summary>
    public int EndPositionRaw { get; private set; }

    /// <summary>该步结束时的压力（PLC 定点原始值）</summary>
    public int EndPressureRaw { get; private set; }

    /// <summary>该步开始时刻</summary>
    public DateTime StartedAt { get; init; } = DateTime.Now;

    /// <summary>该步结束时刻（进行中为 null）</summary>
    public DateTime? FinishedAt { get; private set; }

    /// <summary>该步采样点数</summary>
    public int SampleCount { get; private set; }

    /// <summary>该步耗时（ms；进行中按当前时间计）</summary>
    public double ElapsedMs => ((FinishedAt ?? DateTime.Now) - StartedAt).TotalMilliseconds;

    /// <summary>该步最大压力（mm 无关；PLC 定点原始值转 double）</summary>
    public double MaxPressure => MaxPressureRaw == int.MinValue ? 0 : MaxPressureRaw;

    /// <summary>该步结束位置（mm）</summary>
    public double EndPositionMm => EndPositionRaw / 1000.0;

    /// <summary>该步是否已结束</summary>
    public bool IsClosed => FinishedAt.HasValue;

    /// <summary>以一次采样更新本步统计（位置取最新值作为结束位置）</summary>
    /// <param name="pressureRaw">采样压力</param>
    /// <param name="positionRaw">采样位置（0.001mm）</param>
    internal void Observe(int pressureRaw, int positionRaw)
    {
        if (pressureRaw > MaxPressureRaw)
        {
            MaxPressureRaw = pressureRaw;
            MaxPressurePositionRaw = positionRaw;
        }

        EndPressureRaw = pressureRaw;
        EndPositionRaw = positionRaw;
        SampleCount++;
    }

    /// <summary>封步：记录结束时刻（此后不再更新统计）</summary>
    internal void Close()
    {
        if (!FinishedAt.HasValue)
        {
            FinishedAt = DateTime.Now;
        }
    }
}

/// <summary>曲线原始点（位置-压力）</summary>
/// <param name="X">位置（mm）</param>
/// <param name="Y">压力（PLC 定点原始值）</param>
/// <param name="T">采样时刻</param>
public readonly record struct ServoPressCurvePoint(double X, double Y, DateTime T);
