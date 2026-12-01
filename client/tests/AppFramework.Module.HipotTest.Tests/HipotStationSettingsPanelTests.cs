using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Module.HipotTest.Setting;

namespace AppFramework.Module.HipotTest.Tests;

/// <summary>
/// 需求4 工位设置下沉：绝缘耐压面板 ViewModel <see cref="HipotStationSettingsPanelViewModel"/> 的
/// 载入 / 写回 / 校验契约。
///
/// 为什么值得测：宿主把「模块专属参数」完全交给面板，宿主既不解析也不校验
/// <c>StationHardwareConfig.ModuleSectionJson</c>。若面板反序列化回退、字段映射或
/// 校验任一处断链，工位参数会静默丢失/静默放过，只能在现场测试时才发现。
/// </summary>
public sealed class HipotStationSettingsPanelTests
{
    private const string StationName = "工位1";

    [Fact]
    public void Load_EmptyConfig_UsesFactoryDefaults()
    {
        HipotStationSettingsPanelViewModel panel = new();

        panel.Load(new StationHardwareConfig { StationName = StationName }, new FakeBinding(), () => { });

        Assert.False(panel.IsAcMode);                                            // 默认直流
        Assert.Equal(new HipotStationSection().VoltageLimitKv, panel.VoltageLimitKv);
        Assert.Equal(new HipotStationSection().CurrentLimitMa, panel.CurrentLimitMa);
        Assert.Equal(new HipotStationSection().RampUpSeconds, panel.RampUpSeconds);
    }

    [Fact]
    public void Load_ExposesHardwareBinding()
    {
        FakeBinding hardware = new();
        HipotStationSettingsPanelViewModel panel = new();

        panel.Load(new StationHardwareConfig(), hardware, () => { });

        Assert.Same(hardware, panel.Hardware);
    }

    [Fact]
    public void Load_ExistingModuleSection_RestoresValues()
    {
        string json = JsonSerializer.Serialize(new HipotStationSection
        {
            IsAcMode = true,
            VoltageLimitKv = 3.5,
            CurrentLimitMa = 20,
            RampUpSeconds = 12,
        });

        HipotStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig { ModuleSectionJson = json }, new FakeBinding(), () => { });

        Assert.True(panel.IsAcMode);
        Assert.Equal(3.5, panel.VoltageLimitKv);
        Assert.Equal(20, panel.CurrentLimitMa);
        Assert.Equal(12, panel.RampUpSeconds);
    }

    [Fact]
    public void Load_CorruptModuleSection_FallsBackToDefaults_WithoutThrowing()
    {
        HipotStationSettingsPanelViewModel panel = new();

        // 损坏 JSON 不得让设置页打不开：回退出厂默认
        panel.Load(
            new StationHardwareConfig { ModuleSectionJson = "{ not-a-json" },
            new FakeBinding(),
            () => { });

        Assert.False(panel.IsAcMode);
        Assert.Equal(new HipotStationSection().VoltageLimitKv, panel.VoltageLimitKv);
    }

    [Fact]
    public void WriteTo_PreservesOtherFields_AndRoundTrips()
    {
        HipotStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig { StationName = StationName }, new FakeBinding(), () => { });
        panel.IsAcMode = true;
        panel.VoltageLimitKv = 2.5;
        panel.CurrentLimitMa = 8;
        panel.RampUpSeconds = 30;

        StationHardwareConfig target = new()
        {
            StationName = StationName,
            ModuleId = "HipotTest",
            CollectorName = "采集器A",
            PlcName = "PLC-1",
            PlcStationNumber = 3,
            ScannerName = "扫码枪A",
            InstrumentName = "耐压仪A",
            ChartTitle = "标题",
        };

        StationHardwareConfig written = panel.WriteTo(target);

        // 宿主其它段原样保留（面板只能改 ModuleSectionJson）
        Assert.Same(target, written);
        Assert.Equal(StationName, written.StationName);
        Assert.Equal("HipotTest", written.ModuleId);
        Assert.Equal("采集器A", written.CollectorName);
        Assert.Equal("PLC-1", written.PlcName);
        Assert.Equal(3, written.PlcStationNumber);
        Assert.Equal("扫码枪A", written.ScannerName);
        Assert.Equal("耐压仪A", written.InstrumentName);
        Assert.Equal("标题", written.ChartTitle);

        // 写回的段能被重新载入，值不漂移
        HipotStationSection section = JsonSerializer.Deserialize<HipotStationSection>(written.ModuleSectionJson!)!;
        Assert.True(section.IsAcMode);
        Assert.Equal(2.5, section.VoltageLimitKv);
        Assert.Equal(8, section.CurrentLimitMa);
        Assert.Equal(30, section.RampUpSeconds);

        HipotStationSettingsPanelViewModel reloaded = new();
        reloaded.Load(written, new FakeBinding(), () => { });
        Assert.True(reloaded.IsAcMode);
        Assert.Equal(2.5, reloaded.VoltageLimitKv);
        Assert.Equal(8, reloaded.CurrentLimitMa);
        Assert.Equal(30, reloaded.RampUpSeconds);
    }

    [Fact]
    public void Load_DoesNotReportChange_ButEditingDoes()
    {
        int changes = 0;
        HipotStationSettingsPanelViewModel panel = new();

        panel.Load(
            new StationHardwareConfig
            {
                ModuleSectionJson = JsonSerializer.Serialize(new HipotStationSection { RampUpSeconds = 9 }),
            },
            new FakeBinding(),
            () => changes++);

        // 打开面板不是用户改动：载入期不得触发标脏
        Assert.Equal(0, changes);

        panel.RampUpSeconds = 10;
        Assert.Equal(1, changes);

        panel.RampUpSeconds = 10; // 同值赋值不重复标脏
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Validate_InRange_ReturnsEmpty()
    {
        HipotStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });

        Assert.Empty(panel.Validate());
    }

    [Fact]
    public void Validate_OutOfRange_ReturnsOneErrorPerField()
    {
        HipotStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });

        // UI 控件的上下限挡不住程序化赋值/损坏配置，Validate 必须兜住
        panel.VoltageLimitKv = 0;
        panel.CurrentLimitMa = 200;
        panel.RampUpSeconds = 0;

        Assert.Equal(3, panel.Validate().Count);
    }

    /// <summary>
    /// 最小硬件绑定面桩：面板只读取引用（Load 后原样交模板渲染），
    /// 本用例不涉及通道联动，故各集合给空值即可。
    /// </summary>
    private sealed class FakeBinding : IStationHardwareBinding
    {
        public string ModuleId => "HipotTest";

        public string StationName => HipotStationSettingsPanelTests.StationName;

        public string CollectorName { get; set; } = string.Empty;

        public IReadOnlyList<IStationChannelSelection> ChannelSelections { get; } = [];

        public string PlcName { get; set; } = string.Empty;

        public int PlcStationNumber { get; set; }

        public string ScannerName { get; set; } = string.Empty;

        public string InstrumentName { get; set; } = string.Empty;

        public string AndroidDeviceName { get; set; } = string.Empty;

        public string ServoPressName { get; set; } = string.Empty;

        public IReadOnlyList<string> AvailableCollectors { get; } = [];

        public IReadOnlyList<string> AvailablePlcs { get; } = [];

        public IReadOnlyList<string> AvailableScanners { get; } = [string.Empty];

        public IReadOnlyList<string> AvailableInstruments { get; } = [];

        public IReadOnlyList<string> AvailableAndroidDevices { get; } = [];

        public IReadOnlyList<string> AvailableServoPresses { get; } = [];

        public bool ShowsCollector => false;

        public bool ShowsChannels => false;

        public bool ShowsPlc => false;

        public bool ShowsScanner => false;

        public bool ShowsInstrument => true;

        public bool ShowsAndroidDevice => false;

        public bool ShowsServoPress => false;

        public bool ShowsChart => false;

        public string ChartTitle { get; set; } = string.Empty;

        public string ChartXAxisTitle { get; set; } = string.Empty;

        public string ChartYAxisTitle { get; set; } = string.Empty;

        public double DefaultXMin { get; set; }

        public double DefaultXMax { get; set; }

        public double DefaultYMin { get; set; }

        public double DefaultYMax { get; set; }

        public double ChartFontSize { get; set; }
    }
}
