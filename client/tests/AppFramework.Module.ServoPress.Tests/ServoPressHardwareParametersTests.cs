// ============================================================================
//  文件：ServoPressHardwareParametersTests.cs
//  说明：需求4「参数下沉硬件实例」的编解码断言。
//        宿主只搬运 ParametersJson 字符串（不引用模块类型），所以本面板的
//        序列化/反序列化必须自成闭环：写出的 JSON 一定读得回、读回的段与原段等价、
//        空串与损坏 JSON 都回退出厂默认而不抛（否则硬件设置页会打不开）。
// ============================================================================

using System.Text.Json;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary><see cref="ServoPressStationSettingsPanelViewModel"/> 作为 <c>IHardwareParametersPanel</c> 的编解码断言。</summary>
public sealed class ServoPressHardwareParametersTests
{
    [Fact]
    public void WriteTo_ProducesDeserializableSection()
    {
        ServoPressStationSettingsPanelViewModel panel = new();

        string json = panel.WriteTo();

        Assert.False(string.IsNullOrWhiteSpace(json));
        ServoPressStationSection? section = JsonSerializer.Deserialize<ServoPressStationSection>(json);
        Assert.NotNull(section);
        Assert.Equal(100, section!.PollIntervalMs);
    }

    [Fact]
    public void RoundTrip_PreservesEditedValues()
    {
        ServoPressStationSettingsPanelViewModel panel = new();
        panel.Load(string.Empty, static () => { });

        panel.Section.PollIntervalMs = 250;
        panel.Section.JogSpeed = 77;
        panel.Section.SoftLimitUpper = 123456;
        panel.Section.CalibrationPoints[3].SetPressureLow = 42;
        string first = panel.WriteTo();

        ServoPressStationSettingsPanelViewModel reloaded = new();
        reloaded.Load(first, static () => { });
        string second = reloaded.WriteTo();

        Assert.Equal(first, second);
        Assert.Equal(250, reloaded.Section.PollIntervalMs);
        Assert.Equal(77, reloaded.Section.JogSpeed);
        Assert.Equal(42, reloaded.Section.CalibrationPoints[3].SetPressureLow);
    }

    [Fact]
    public void Load_EmptyJson_FallsBackToFactoryDefaults()
    {
        ServoPressStationSettingsPanelViewModel panel = new();
        panel.Load(string.Empty, static () => { });

        Assert.Equal(ServoPressStationSection.CreateDefault().PollIntervalMs, panel.Section.PollIntervalMs);
        Assert.Equal(20, panel.Section.CalibrationPoints.Count);
        Assert.Equal(10, panel.Section.CompensationPoints.Count);
    }

    [Fact]
    public void Load_CorruptJson_FallsBackWithoutThrowing()
    {
        ServoPressStationSettingsPanelViewModel panel = new();

        panel.Load("{ not json", static () => { });

        Assert.Equal(100, panel.Section.PollIntervalMs);
    }

    [Fact]
    public void Load_RaisesChangedMarker_SoHostCanMarkDirty()
    {
        ServoPressStationSettingsPanelViewModel panel = new();
        int changed = 0;

        panel.Load("{}", () => changed++);
        panel.MarkChanged();

        Assert.Equal(1, changed);
    }

    [Fact]
    public void Validate_DefaultSection_Passes()
    {
        ServoPressStationSettingsPanelViewModel panel = new();
        panel.Load(string.Empty, static () => { });

        Assert.Empty(panel.Validate());
    }

    [Fact]
    public void Validate_OutOfRangePollInterval_Fails()
    {
        ServoPressStationSettingsPanelViewModel panel = new();
        panel.Load(string.Empty, static () => { });

        panel.Section.PollIntervalMs = 1;

        Assert.NotEmpty(panel.Validate());
    }

    [Fact]
    public void Validate_EqualSensorVoltages_Fails()
    {
        // 两点相同会让 PLC 侧压力换算除零，必须在保存前拦住
        ServoPressStationSettingsPanelViewModel panel = new();
        panel.Load(string.Empty, static () => { });

        panel.Section.SensorNoLoadVoltage = 5000;
        panel.Section.SensorRatedVoltage = 5000;

        Assert.NotEmpty(panel.Validate());
    }
}
