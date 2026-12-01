using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Module.TorqueTest.Setting;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 需求4 工位设置下沉：扭力面板 ViewModel <see cref="TorqueStationSettingsPanelViewModel"/> 的
/// 载入 / 写回 / 校验契约。
///
/// 为什么值得测：宿主把「模块专属参数」完全交给面板，宿主既不解析也不校验
/// <c>StationHardwareConfig.ModuleSectionJson</c>。单位回退、字段映射或
/// 「下限大于上限」这类跨字段校验任一处断链都会静默通过保存。
/// </summary>
public sealed class TorqueStationSettingsPanelTests
{
    [Fact]
    public void Load_EmptyConfig_UsesFactoryDefaults()
    {
        TorqueStationSettingsPanelViewModel panel = new();

        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });

        Assert.Equal("N·m", panel.Unit);
        Assert.True(panel.ZeroBeforeTest);
        Assert.Equal(5.0, panel.UpperLimit);
        Assert.Equal(0.1, panel.LowerLimit);
    }

    [Fact]
    public void Load_UnknownUnit_FallsBackToFirstOption()
    {
        // 单位不在候选项内（人工编辑/旧版配置）→ 取首项，避免下拉空白且写回非法值
        string json = JsonSerializer.Serialize(new TorqueStationSection { Unit = "ozf·in" });

        TorqueStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig { ModuleSectionJson = json }, new FakeBinding(), () => { });

        Assert.Equal(panel.Units[0], panel.Unit);
    }

    [Fact]
    public void WriteTo_PreservesOtherFields_AndRoundTrips()
    {
        TorqueStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });
        panel.Unit = "kgf·cm";
        panel.ZeroBeforeTest = false;
        panel.UpperLimit = 12.5;
        panel.LowerLimit = 1.5;

        StationHardwareConfig target = new()
        {
            StationName = "工位2",
            ModuleId = "TorqueTest",
            CollectorName = "采集器A",
            PlcName = "PLC-1",
            PlcStationNumber = 2,
            ChartTitle = "扭矩曲线",
        };

        StationHardwareConfig written = panel.WriteTo(target);

        // 宿主其它段原样保留（面板只能改 ModuleSectionJson）
        Assert.Same(target, written);
        Assert.Equal("工位2", written.StationName);
        Assert.Equal("TorqueTest", written.ModuleId);
        Assert.Equal("采集器A", written.CollectorName);
        Assert.Equal("PLC-1", written.PlcName);
        Assert.Equal(2, written.PlcStationNumber);
        Assert.Equal("扭矩曲线", written.ChartTitle);

        TorqueStationSettingsPanelViewModel reloaded = new();
        reloaded.Load(written, new FakeBinding(), () => { });
        Assert.Equal("kgf·cm", reloaded.Unit);
        Assert.False(reloaded.ZeroBeforeTest);
        Assert.Equal(12.5, reloaded.UpperLimit);
        Assert.Equal(1.5, reloaded.LowerLimit);
    }

    [Fact]
    public void Validate_DefaultLimits_ReturnsEmpty()
    {
        TorqueStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });

        Assert.Empty(panel.Validate());
    }

    [Fact]
    public void Validate_LowerGreaterThanUpper_ReturnsError()
    {
        TorqueStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });
        panel.UpperLimit = 1;
        panel.LowerLimit = 3;

        IReadOnlyList<string> errors = panel.Validate();

        // 文案本身由 resx 提供（随语言切换），此处只锁「确实产出一条可读错误 → 阻断保存」
        Assert.Single(errors);
        Assert.False(string.IsNullOrWhiteSpace(errors[0]));
    }

    [Fact]
    public void Load_DoesNotReportChange_ButEditingDoes()
    {
        int changes = 0;
        TorqueStationSettingsPanelViewModel panel = new();

        panel.Load(
            new StationHardwareConfig
            {
                ModuleSectionJson = JsonSerializer.Serialize(new TorqueStationSection { UpperLimit = 7 }),
            },
            new FakeBinding(),
            () => changes++);

        Assert.Equal(0, changes);

        panel.UpperLimit = 8;
        Assert.Equal(1, changes);
    }

    /// <summary>最小硬件绑定面桩：面板只读取引用（Load 后原样交模板渲染）。</summary>
    private sealed class FakeBinding : IStationHardwareBinding
    {
        public string ModuleId => "TorqueTest";

        public string StationName => "工位2";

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

        public bool ShowsCollector => true;

        public bool ShowsChannels => true;

        public bool ShowsPlc => true;

        public bool ShowsScanner => true;

        public bool ShowsInstrument => false;

        public bool ShowsAndroidDevice => false;

        public bool ShowsServoPress => false;

        public bool ShowsChart => true;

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
