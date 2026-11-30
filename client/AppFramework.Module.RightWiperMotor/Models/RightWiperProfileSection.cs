using AppFramework.Core.Config.Model;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor.Models;

public sealed class RightWiperProfileSection : IModuleProfileSection
{
    public string ModuleId { get; set; } = RightWiperContext.ModuleIdValue;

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

    [ConfigRange(0, 3600)]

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

    public string AdbPath { get; set; } = string.Empty;

    public string AdbDeviceId { get; set; } = string.Empty;

    [ConfigRange(100, 120000)]
    public int AdbCommandTimeoutMs { get; set; } = 5000;

    [ConfigRange(0, 60000)]
    public int AdbRateLimitMs { get; set; } = 800;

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

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (ClosedLoopReadTimes < 3)
        {
            errors.Add("闭环空载读取次数至少为 3");
        }

        if (ClosedLoopReadIntervalMs <= 0)
        {
            errors.Add("闭环空载读取间隔必须大于 0");
        }

        if (PlcUnloadReadSeconds < 0 || PlcLoadReadSeconds < 0)
        {
            errors.Add("PLC 读取时间不能为负数");
        }

        if (string.IsNullOrWhiteSpace(DriveLetter))
        {
            errors.Add("单件文件保存根目录不能为空");
        }

        foreach (RightWiperNumericItemSetting item in GetNumericItems())
        {
            if (!item.IsValidRange)
            {
                errors.Add($"{item.TestName} 的范围格式无效");
            }
        }

        return errors;
    }
}
