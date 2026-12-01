using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Module.VirtualPosition.Setting;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 需求4 工位设置下沉：虚位面板 ViewModel <see cref="VirtualPositionStationSettingsPanelViewModel"/>
/// 的载入 / 写回 / 校验契约。
///
/// 为什么值得测：宿主把「模块专属参数」完全交给面板，宿主既不解析也不校验
/// <c>StationHardwareConfig.ModuleSectionJson</c>。负值字段（原点偏移/公差下限）
/// 的映射与符号方向、单位回退、公差带倒置校验任一处断链都会静默通过保存。
/// </summary>
public sealed class VirtualPositionStationSettingsPanelTests
{
    [Fact]
    public void Load_EmptyConfig_UsesFactoryDefaults()
    {
        VirtualPositionStationSettingsPanelViewModel panel = new();

        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });

        Assert.Equal("mm", panel.Unit);
        Assert.Equal(0, panel.MechanicalOriginOffset);
        Assert.Equal(0.5, panel.ToleranceUpper);
        Assert.Equal(-0.5, panel.ToleranceLower);
    }

    [Fact]
    public void Load_UnknownUnit_FallsBackToFirstOption()
    {
        // 单位不在候选项内（人工编辑/旧版配置）→ 取首项，避免下拉空白且写回非法值
        string json = JsonSerializer.Serialize(new VirtualPositionStationSection { Unit = "inch" });

        VirtualPositionStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig { ModuleSectionJson = json }, new FakeBinding(), () => { });

        Assert.Equal(panel.Units[0], panel.Unit);
    }

    [Fact]
    public void WriteTo_PreservesOtherFields_AndRoundTrips()
    {
        VirtualPositionStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });
        panel.Unit = "cm";
        panel.MechanicalOriginOffset = -1.25;
        panel.ToleranceUpper = 0.25;
        panel.ToleranceLower = -0.75;

        StationHardwareConfig target = new()
        {
            StationName = "工位3",
            ModuleId = "VirtualPosition",
            CollectorName = "采集器B",
            PlcName = "PLC-2",
            PlcStationNumber = 1,
            ChartYAxisTitle = "虚位",
        };

        StationHardwareConfig written = panel.WriteTo(target);

        // 宿主其它段原样保留（面板只能改 ModuleSectionJson）
        Assert.Same(target, written);
        Assert.Equal("工位3", written.StationName);
        Assert.Equal("VirtualPosition", written.ModuleId);
        Assert.Equal("采集器B", written.CollectorName);
        Assert.Equal("PLC-2", written.PlcName);
        Assert.Equal(1, written.PlcStationNumber);
        Assert.Equal("虚位", written.ChartYAxisTitle);

        VirtualPositionStationSettingsPanelViewModel reloaded = new();
        reloaded.Load(written, new FakeBinding(), () => { });
        Assert.Equal("cm", reloaded.Unit);
        Assert.Equal(-1.25, reloaded.MechanicalOriginOffset); // 负偏移符号不得丢失
        Assert.Equal(0.25, reloaded.ToleranceUpper);
        Assert.Equal(-0.75, reloaded.ToleranceLower);
    }

    [Fact]
    public void Validate_DefaultTolerance_ReturnsEmpty()
    {
        VirtualPositionStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });

        Assert.Empty(panel.Validate());
    }

    [Fact]
    public void Validate_ToleranceInverted_ReturnsError()
    {
        VirtualPositionStationSettingsPanelViewModel panel = new();
        panel.Load(new StationHardwareConfig(), new FakeBinding(), () => { });
        panel.ToleranceUpper = -1;
        panel.ToleranceLower = 1;

        IReadOnlyList<string> errors = panel.Validate();

        // 文案本身由 resx 提供（随语言切换），此处只锁「确实产出一条可读错误 → 阻断保存」
        Assert.Single(errors);
        Assert.False(string.IsNullOrWhiteSpace(errors[0]));
    }

    [Fact]
    public void Load_DoesNotReportChange_ButEditingDoes()
    {
        int changes = 0;
        VirtualPositionStationSettingsPanelViewModel panel = new();

        panel.Load(
            new StationHardwareConfig
            {
                ModuleSectionJson = JsonSerializer.Serialize(new VirtualPositionStationSection { ToleranceUpper = 2 }),
            },
            new FakeBinding(),
            () => changes++);

        Assert.Equal(0, changes);

        panel.ToleranceUpper = 3;
        Assert.Equal(1, changes);
    }

    /// <summary>最小硬件绑定面桩：面板只读取引用（Load 后原样交模板渲染）。</summary>
    private sealed class FakeBinding : IStationHardwareBinding
    {
        public string ModuleId => "VirtualPosition";

        public string StationName => "工位3";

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
