using AppFramework.Core.Config.Model;
using AppFramework.Core.Internationalization;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor.Models;

public sealed class RightWiperProfileSection : IRightWiperProfileSection
{
    public string ModuleId { get; set; } = RightWiperContext.ModuleIdValue;

    public RightWiperNumericItemSetting LoadSpeed { get; set; } = new()
    {
        TestName = "正转-负载转速/rpm",
        Unit = "rpm",
        RangeText = "[122,148];",
    };

    public RightWiperNumericItemSetting ForwardNoLoadCurrent { get; set; } = new()
    {
        TestName = "正转-空载电流/mA",
        Unit = "mA",
        RangeText = "[10,70];",
    };

    public RightWiperNumericItemSetting ReverseNoLoadCurrent { get; set; } = new()
    {
        TestName = "反转-空载电流/mA",
        Unit = "mA",
        RangeText = "[10,70];",
    };

    public RightWiperNumericItemSetting ForwardLoadCurrent { get; set; } = new()
    {
        TestName = "正转-负载电流/mA",
        Unit = "mA",
        RangeText = "[10,120];",
    };

    public RightWiperNumericItemSetting StaticCurrent { get; set; } = new()
    {
        TestName = "静态电流/mA",
        Unit = "mA",
        RangeText = "[-10,10];",
    };

    public RightWiperNumericItemSetting LayoutVoltage { get; set; } = new()
    {
        TestName = "右边刷外摆到位电位器电压/mV",
        Unit = "mV",
        RangeText = "[1300,1415];",
    };

    public RightWiperNumericItemSetting TakebackVoltage { get; set; } = new()
    {
        TestName = "右边刷收回到位电位器电压/mV",
        Unit = "mV",
        RangeText = "[1780,1880];",
    };

    public RightWiperNumericItemSetting TakebackCurrent { get; set; } = new()
    {
        TestName = "右边刷收回过程电流/mA",
        Unit = "mA",
        RangeText = "[1,350];",
    };

    public RightWiperNumericItemSetting HeightDiff { get; set; } = new()
    {
        TestName = "测高/mm",
        Unit = "mm",
        RangeText = "[2.1,2.9];",
    };

    /// <summary>空载（正转/反转）旋转电压（mV）。</summary>
    [ConfigRange(0, 24000, DecimalPlaces = 0, Increment = 100)]
    public int TargetVoltageMv { get; set; } = 7500;

    /// <summary>负载（正转）旋转电压（mV），与空载电压分开设置。</summary>
    [ConfigRange(0, 24000, DecimalPlaces = 0, Increment = 100)]
    public int LoadVoltageMv { get; set; } = 7500;

    [ConfigRange(3, 1000, DecimalPlaces = 0, Increment = 1)]
    public int SampleTimes { get; set; } = 10;

    [ConfigRange(10, 60000)]
    public double SampleIntervalMs { get; set; } = 500;

    /// <summary>负载电流采集次数（负载期间同时采集主板电流与 PLC 转速）。</summary>
    [ConfigRange(3, 1000, DecimalPlaces = 0, Increment = 1)]
    public int LoadSampleTimes { get; set; } = 6;

    /// <summary>负载电流采集间隔（ms）。</summary>
    [ConfigRange(10, 60000)]
    public double LoadSampleIntervalMs { get; set; } = 500;

    /// <summary>反转缩回的持续时间（s）：测高伸出完成后反转使套筒缩回到位。</summary>
    [ConfigRange(0, 3600)]
    public double LoadReverseSeconds { get; set; } = 3;

    /// <summary>PLC 转速原始值到 rpm 的换算系数（rpm = |原始值| × 系数），默认 1 表示直接使用原始值。</summary>
    [ConfigRange(0.000001, 100000, DecimalPlaces = 6, Increment = 0.000001)]
    public double SpeedCoefficient { get; set; } = 1;

    [ConfigRange(0, 3600)]
    public double LayoutPauseSeconds { get; set; } = 2;

    [ConfigRange(0, 3600)]
    public double TakebackPauseSeconds { get; set; } = 2;

    /// <summary>正转伸出的持续时间（s）：复用负载正转采样时的旋转，从施加负载正转电压起累计；到时直接停机并测伸出高度。</summary>
    [ConfigRange(0, 3600)]
    public double HeightReverseSeconds { get; set; } = 3;

    /// <summary>
    /// 测试流程单步统一超时（s，0 = 不限制）：测试流程的每个步骤超过该时长即判定卡死，
    /// 中止本轮并写详细诊断日志（步骤名/耗时/最近进度/PLC 与主板快照）。
    /// </summary>
    [ConfigRange(0, 7200)]
    public double StepTimeoutSeconds { get; set; } = 120;

    /// <summary>等待 PLC 就绪信号（ready=1）的单次超时（s）：PLC 侧避让等待较久时可调大。</summary>
    [ConfigRange(1, 3600)]
    public double PlcReadyTimeoutSeconds { get; set; } = 15;

    /// <summary>PLC 就绪握手的最大尝试次数（含首次；每次超时后重发控制值再等一轮）。</summary>
    [ConfigRange(1, 20, DecimalPlaces = 0, Increment = 1)]
    public int PlcReadyMaxAttempts { get; set; } = 2;

    public RightWiperLoadSpeedAggregation LoadSpeedAggregation { get; set; } = RightWiperLoadSpeedAggregation.Average;

    public string DriveLetter { get; set; } = @"C:\TestReport_ForDTAS";

    public string StationId { get; set; } = "ET72005";

    public string StationName { get; set; } = "BR1910 ReportUpload";

    public string TestSite { get; set; } = "Test1";

    public string ProjectName { get; set; } = "TR194";

    public string OperatorId { get; set; } = string.Empty;

    public string TestSoftwareRevision { get; set; } = string.Empty;

    public string PcName { get; set; } = Environment.MachineName;

    /// <summary>
    /// 主页测试项的显示顺序（存属性名，重命名测试项不影响排序）。
    /// 旧档案缺省为空，按 <see cref="NumericItemKeys"/> 的默认顺序展示。
    /// </summary>
    public List<string> NumericItemOrder { get; set; } = [];

    public static readonly string[] NumericItemKeys =
    [
        nameof(LoadSpeed),
        nameof(ForwardNoLoadCurrent),
        nameof(ReverseNoLoadCurrent),
        nameof(ForwardLoadCurrent),
        nameof(StaticCurrent),
        nameof(LayoutVoltage),
        nameof(TakebackVoltage),
        nameof(TakebackCurrent),
        nameof(HeightDiff),
    ];

    /// <summary>协议规范顺序（引擎执行/缺省显示用），界面顺序见 <see cref="GetOrderedNumericItems"/>。</summary>
    public IReadOnlyList<RightWiperNumericItemSetting> GetNumericItems() =>
    [
        LoadSpeed,
        ForwardNoLoadCurrent,
        ReverseNoLoadCurrent,
        ForwardLoadCurrent,
        StaticCurrent,
        LayoutVoltage,
        TakebackVoltage,
        TakebackCurrent,
        HeightDiff,
    ];

    public RightWiperNumericItemSetting GetNumericItem(string key) => key switch
    {
        nameof(LoadSpeed) => LoadSpeed,
        nameof(ForwardNoLoadCurrent) => ForwardNoLoadCurrent,
        nameof(ReverseNoLoadCurrent) => ReverseNoLoadCurrent,
        nameof(ForwardLoadCurrent) => ForwardLoadCurrent,
        nameof(StaticCurrent) => StaticCurrent,
        nameof(LayoutVoltage) => LayoutVoltage,
        nameof(TakebackVoltage) => TakebackVoltage,
        nameof(TakebackCurrent) => TakebackCurrent,
        nameof(HeightDiff) => HeightDiff,
        _ => LoadSpeed,
    };

    /// <summary>显示顺序：档案顺序在前，缺失/非法键按默认顺序补足，保证恰好 9 项。</summary>
    public IReadOnlyList<string> GetNumericItemOrder() =>
        RightWiperNumericOrder.Resolve(NumericItemOrder, NumericItemKeys);

    /// <summary>档案显示顺序的数值测试项，主页与结果持久化保持一致。</summary>
    public IReadOnlyList<RightWiperNumericItemSetting> GetOrderedNumericItems() =>
        [.. GetNumericItemOrder().Select(GetNumericItem)];

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (TargetVoltageMv <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_TargetVoltage"]);
        }

        if (LoadVoltageMv <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_LoadVoltage"]);
        }

        if (SampleTimes < 3)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_SampleTimes"]);
        }

        if (SampleIntervalMs <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_SampleInterval"]);
        }

        if (LoadSampleTimes < 3)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_LoadSampleTimes"]);
        }

        if (LoadSampleIntervalMs <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_LoadSampleInterval"]);
        }

        if (PlcReadyTimeoutSeconds <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_PlcReadyTimeout"]);
        }

        if (PlcReadyMaxAttempts < 1)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_PlcReadyAttempts"]);
        }

        if (LayoutPauseSeconds < 0
            || TakebackPauseSeconds < 0
            || LoadReverseSeconds < 0
            || HeightReverseSeconds < 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_PauseNegative"]);
        }

        if (string.IsNullOrWhiteSpace(DriveLetter))
        {
            errors.Add(LanguageManager.Instance["RW_Validation_DriveLetter"]);
        }

        foreach (RightWiperNumericItemSetting item in GetNumericItems())
        {
            if (!item.IsValidRange)
            {
                errors.Add(string.Format(
                    LanguageManager.Instance["RW_Validation_RangeFormat"],
                    item.TestName));
            }
        }

        return errors;
    }
}
