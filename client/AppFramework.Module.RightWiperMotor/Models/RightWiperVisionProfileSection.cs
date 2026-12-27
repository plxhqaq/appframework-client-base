using AppFramework.Core.Config.Model;
using AppFramework.Core.Internationalization;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor.Models;

/// <summary>右边刷视觉检测档案段，承载 TR155 原测试流程。</summary>
public sealed class RightWiperVisionProfileSection : IRightWiperProfileSection
{
    public string ModuleId { get; set; } = RightWiperContext.VisionModuleIdValue;

    public RightWiperNumericItemSetting StaticCurrent { get; set; } = new()
    {
        TestName = "静态电流/mA",
        Unit = "mA",
        RangeText = "[-10,10];",
    };

    public RightWiperNumericItemSetting ClosedLoopSpeed { get; set; } = new()
    {
        TestName = "空载转速/rpm（有速度闭环）",
        Unit = "rpm",
        RangeText = "[122,148];",
    };

    public RightWiperNumericItemSetting ClosedLoopCurrent { get; set; } = new()
    {
        TestName = "空载电流/mA（有速度闭环）",
        Unit = "mA",
        RangeText = "[10,70];",
    };

    public RightWiperNumericItemSetting LoadCurrent { get; set; } = new()
    {
        TestName = "负载电流（无速度闭环）/mA",
        Unit = "mA",
        RangeText = "[10,120];",
    };

    public RightWiperNumericItemSetting LoadSpeed { get; set; } = new()
    {
        TestName = "负载转速（无速度闭环）/rpm",
        Unit = "rpm",
        RangeText = "[104,126];",
    };

    public RightWiperNumericItemSetting ZeroLocationAngle { get; set; } = new()
    {
        TestName = "边刷停位置角度/°",
        Unit = "°",
        RangeText = "[-12,12];",
    };

    public RightWiperNumericItemSetting LayoutVoltage { get; set; } = new()
    {
        TestName = "右边刷外摆到位电位器电压/mV",
        Unit = "mV",
        RangeText = "[1283,1430];",
    };

    public RightWiperNumericItemSetting TakebackVoltage { get; set; } = new()
    {
        TestName = "右边刷收回到位电位器电压/mV",
        Unit = "mV",
        RangeText = "[1778,1890];",
    };

    public RightWiperNumericItemSetting TakebackCurrent { get; set; } = new()
    {
        TestName = "右边刷收回过程电流/mA",
        Unit = "mA",
        RangeText = "[1,350];",
    };

    [ConfigRange(0, 100000, DecimalPlaces = 0, Increment = 1)]
    public int FirstSpeed { get; set; } = 135;

    [ConfigRange(0, 100000, DecimalPlaces = 0, Increment = 1)]
    public int SecondSpeed { get; set; } = 115;

    /// <summary>PLC 转速原始值到 rpm 的换算系数（rpm = |原始值| × 系数），默认 1 表示直接使用原始值。</summary>
    [ConfigRange(0.000001, 100000, DecimalPlaces = 6, Increment = 0.000001)]
    public double SpeedCoefficient { get; set; } = 1;

    [ConfigRange(3, 1000, DecimalPlaces = 0, Increment = 1)]
    public int ClosedLoopReadTimes { get; set; } = 10;

    [ConfigRange(10, 60000)]
    public double ClosedLoopReadIntervalMs { get; set; } = 500;

    [ConfigRange(0, 3600)]
    public double PlcUnloadReadSeconds { get; set; } = 5;

    [ConfigRange(0, 3600)]
    public double PlcLoadReadSeconds { get; set; } = 5;

    [ConfigRange(0, 3600)]
    public double LayoutPauseSeconds { get; set; } = 2;

    [ConfigRange(0, 3600)]
    public double TakebackPauseSeconds { get; set; } = 2;

    /// <summary>等待 PLC 就绪信号（ready=1）的单次超时（s）：PLC 侧避让等待较久时可调大。</summary>
    [ConfigRange(1, 3600)]
    public double PlcReadyTimeoutSeconds { get; set; } = 15;

    /// <summary>PLC 就绪握手的最大尝试次数（含首次；每次超时后重发控制值再等一轮）。</summary>
    [ConfigRange(1, 20, DecimalPlaces = 0, Increment = 1)]
    public int PlcReadyMaxAttempts { get; set; } = 2;

    public RightWiperLoadSpeedAggregation LoadSpeedAggregation { get; set; } = RightWiperLoadSpeedAggregation.Max;

    public ushort ExpectedRotationDirection { get; set; } = 1;

    public string DriveLetter { get; set; } = @"C:\TestReport_ForDTAS";

    public string StationId { get; set; } = "ET72005";

    public string StationName { get; set; } = "BR1910 ReportUpload";

    public string TestSite { get; set; } = "Test1";

    public string ProjectName { get; set; } = "TR155";

    public string OperatorId { get; set; } = string.Empty;

    public string TestSoftwareRevision { get; set; } = string.Empty;

    public string PcName { get; set; } = Environment.MachineName;

    /// <summary>主页/持久化的数值项顺序（存属性名，重命名测试项不影响排序）。</summary>
    public List<string> NumericItemOrder { get; set; } = [];

    public static readonly string[] NumericItemKeys =
    [
        nameof(StaticCurrent),
        nameof(ClosedLoopSpeed),
        nameof(ClosedLoopCurrent),
        nameof(LoadCurrent),
        nameof(LoadSpeed),
        nameof(ZeroLocationAngle),
        nameof(LayoutVoltage),
        nameof(TakebackVoltage),
        nameof(TakebackCurrent),
    ];

    public IReadOnlyList<RightWiperNumericItemSetting> GetNumericItems() =>
    [
        StaticCurrent,
        ClosedLoopSpeed,
        ClosedLoopCurrent,
        LoadCurrent,
        LoadSpeed,
        ZeroLocationAngle,
        LayoutVoltage,
        TakebackVoltage,
        TakebackCurrent,
    ];

    public RightWiperNumericItemSetting GetNumericItem(string key) => key switch
    {
        nameof(StaticCurrent) => StaticCurrent,
        nameof(ClosedLoopSpeed) => ClosedLoopSpeed,
        nameof(ClosedLoopCurrent) => ClosedLoopCurrent,
        nameof(LoadCurrent) => LoadCurrent,
        nameof(LoadSpeed) => LoadSpeed,
        nameof(ZeroLocationAngle) => ZeroLocationAngle,
        nameof(LayoutVoltage) => LayoutVoltage,
        nameof(TakebackVoltage) => TakebackVoltage,
        nameof(TakebackCurrent) => TakebackCurrent,
        _ => StaticCurrent,
    };

    public IReadOnlyList<string> GetNumericItemOrder() =>
        RightWiperNumericOrder.Resolve(NumericItemOrder, NumericItemKeys);

    public IReadOnlyList<RightWiperNumericItemSetting> GetOrderedNumericItems() =>
        [.. GetNumericItemOrder().Select(GetNumericItem)];

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (ClosedLoopReadTimes < 3)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_ClosedLoopReadTimes"]);
        }

        if (ClosedLoopReadIntervalMs <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_ClosedLoopReadInterval"]);
        }

        if (PlcUnloadReadSeconds < 0 || PlcLoadReadSeconds < 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_PlcReadSeconds"]);
        }

        if (PlcReadyTimeoutSeconds <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_PlcReadyTimeout"]);
        }

        if (PlcReadyMaxAttempts < 1)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_PlcReadyAttempts"]);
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
