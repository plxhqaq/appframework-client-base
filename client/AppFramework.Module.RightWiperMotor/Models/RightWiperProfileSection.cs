using AppFramework.Core.Config.Model;
using AppFramework.Core.Internationalization;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor.Models;

public sealed class RightWiperProfileSection : IModuleProfileSection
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

    public RightWiperDetectionMode DetectionMode { get; set; } = RightWiperDetectionMode.ExternalSensor;

    [ConfigRange(0, 24000, DecimalPlaces = 0, Increment = 100)]
    public int TargetVoltageMv { get; set; } = 7500;

    [ConfigRange(3, 1000, DecimalPlaces = 0, Increment = 1)]
    public int SampleTimes { get; set; } = 10;

    [ConfigRange(10, 60000)]
    public double SampleIntervalMs { get; set; } = 500;

    [ConfigRange(0, 3600)]
    public double LayoutPauseSeconds { get; set; } = 2;

    [ConfigRange(0, 3600)]
    public double TakebackPauseSeconds { get; set; } = 2;

    [ConfigRange(0, 3600)]
    public double HeightForwardSeconds { get; set; } = 5;

    [ConfigRange(0, 3600)]
    public double HeightReverseSeconds { get; set; } = 5;

    public RightWiperLoadSpeedAggregation LoadSpeedAggregation { get; set; } = RightWiperLoadSpeedAggregation.Average;

    public string DriveLetter { get; set; } = @"C:\TestReport_ForDTAS";

    public string StationId { get; set; } = "ET72005";

    public string StationName { get; set; } = "BR1910 ReportUpload";

    public string TestSite { get; set; } = "Test1";

    public string ProjectName { get; set; } = "TR194";

    public string OperatorId { get; set; } = string.Empty;

    public string TestSoftwareRevision { get; set; } = string.Empty;

    public string PcName { get; set; } = Environment.MachineName;

    public bool EnableSingleItemFile { get; set; } = true;
    public bool EnableDailySummaryFile { get; set; } = true;
    public bool EnableStationSummaryFile { get; set; } = true;
    public string SummaryRoot { get; set; } = string.Empty;
    public string TemplateVersion { get; set; } = "v1";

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
        nameof(StaticCurrent),
        nameof(LayoutVoltage),
        nameof(TakebackVoltage),
        nameof(TakebackCurrent),
        nameof(HeightDiff),
    ];

    /// <summary>固定格式文件/测试引擎使用的规范顺序（协议顺序，不随显示顺序变化）。</summary>
    public IReadOnlyList<RightWiperNumericItemSetting> GetNumericItems() =>
    [
        LoadSpeed,
        ForwardNoLoadCurrent,
        ReverseNoLoadCurrent,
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
        nameof(StaticCurrent) => StaticCurrent,
        nameof(LayoutVoltage) => LayoutVoltage,
        nameof(TakebackVoltage) => TakebackVoltage,
        nameof(TakebackCurrent) => TakebackCurrent,
        nameof(HeightDiff) => HeightDiff,
        _ => LoadSpeed,
    };

    /// <summary>显示顺序：档案顺序在前，缺失/非法键按默认顺序补足，保证恰好 8 项。</summary>
    public IReadOnlyList<string> GetNumericItemOrder()
    {
        NumericItemOrder ??= [];
        List<string> order = [];
        foreach (string key in NumericItemOrder)
        {
            if (NumericItemKeys.Contains(key) && !order.Contains(key))
            {
                order.Add(key);
            }
        }

        foreach (string key in NumericItemKeys)
        {
            if (!order.Contains(key))
            {
                order.Add(key);
            }
        }

        return order;
    }

    /// <summary>主页展示顺序的数值测试项（固定格式文件仍用 <see cref="GetNumericItems"/>）。</summary>
    public IReadOnlyList<RightWiperNumericItemSetting> GetOrderedNumericItems() =>
        [.. GetNumericItemOrder().Select(GetNumericItem)];

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (TargetVoltageMv <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_TargetVoltage"]);
        }

        if (SampleTimes < 3)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_SampleTimes"]);
        }

        if (SampleIntervalMs <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_SampleInterval"]);
        }

        if (LayoutPauseSeconds < 0
            || TakebackPauseSeconds < 0
            || HeightForwardSeconds < 0
            || HeightReverseSeconds < 0)
        {
            errors.Add(LanguageManager.Instance["RW_Validation_PauseNegative"]);
        }

        if (EnableSingleItemFile && string.IsNullOrWhiteSpace(DriveLetter))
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
