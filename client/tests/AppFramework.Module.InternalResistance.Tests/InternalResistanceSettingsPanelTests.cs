using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Module;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Setting;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceSettingsPanelTests
{
    [Fact]
    public void Load_EmptySection_UsesDefaults_AndWriteTo_PersistsJson()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        StationHardwareConfig config = new() { StationName = "S1", ModuleSectionJson = null };
        int changed = 0;

        vm.Load(config, new FakeHardwareBinding(), () => changed++);
        config = vm.WriteTo(config);

        InternalResistanceStationSection parsed =
            InternalResistanceStationSectionSerializer.Parse(config.ModuleSectionJson);
        Assert.Single(parsed.SubStations);
        Assert.Equal(0, changed); // 打开面板不是用户改动：载入期不得标脏
    }

    [Fact]
    public void Load_DoesNotReportChange_ButEditingDoes()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;

        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => changed++);

        // 载入期抑制 changed：宿主不会因「打开面板」就启用保存
        Assert.Equal(0, changed);

        vm.SubStations[0].AddressStart = 100;
        Assert.Equal(1, changed);

        vm.BarcodeLength = 24;
        Assert.Equal(2, changed);

        vm.BarcodeLength = 24; // 同值赋值不重复标脏
        Assert.Equal(2, changed);
    }

    [Fact]
    public void EditRow_UpdatesSection_AndRaisesChanged()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => changed++);

        vm.SubStations[0].FirstChannel = 2;
        vm.SubStations[0].ChannelCount = 6;

        Assert.Equal(2, vm.Section.SubStations[0].FirstChannel);
        Assert.Equal(6, vm.Section.SubStations[0].ChannelCount);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Validate_OverlappingWindows_ReturnsLocalizedMessage()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });
        vm.AddSubStation();
        vm.SubStations[1].FirstChannel = 8;

        IReadOnlyList<string> errors = vm.Validate();

        Assert.Contains(errors, e => e.Contains("通道", StringComparison.Ordinal) || e.Contains("channel", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Defaults_ReturnsEmpty()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });

        Assert.Empty(vm.Validate());
    }

    [Fact]
    public void Validate_WindowBeyond16Channels_IsRejected()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });
        vm.AddSubStation();
        vm.SubStations[1].FirstChannel = 40;

        Assert.NotEmpty(vm.Validate());
    }

    [Fact]
    public void AddSubStation_AppendsRow_AndReportsUnavailableChannelWindow()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => changed++);

        InternalResistanceSubStationRowViewModel added = vm.AddSubStation();

        Assert.Equal(2, vm.SubStations.Count);
        Assert.Equal(2, vm.Section.SubStations.Count);
        Assert.Same(added, vm.SubStations[1]);
        Assert.Equal(added.AddressStart, vm.Section.SubStations[1].AddressStart);
        Assert.Equal(added.FirstChannel, vm.Section.SubStations[1].FirstChannel);
        Assert.Empty(vm.Validate());
        Assert.Equal(1, changed); // 结构变更（增行）必须标脏
    }

    [Fact]
    public void EditingBounds_ClampsBarcodeAndChannelsToPhysicalLimits()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });

        vm.BarcodeLength = 64;
        vm.SubStations[0].FirstChannel = 64;
        vm.SubStations[0].ChannelCount = 64;

        Assert.Equal(24, vm.BarcodeLength);
        Assert.Equal(16, vm.SubStations[0].FirstChannel);
        Assert.Equal(16, vm.SubStations[0].ChannelCount);
        vm.BarcodeLength = 0;
        Assert.Equal(1, vm.BarcodeLength);
    }

    [Fact]
    public void RemoveSubStation_DropsRow_ButKeepsAtLeastOne()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => changed++);

        vm.AddSubStation();
        Assert.True(vm.RemoveSubStation(vm.SubStations[1]));
        Assert.Single(vm.SubStations);
        Assert.Single(vm.Section.SubStations);
        Assert.False(vm.RemoveSubStation(vm.SubStations[0]));
        Assert.Single(vm.Section.SubStations);
        Assert.Empty(vm.Validate());
        Assert.Equal(2, changed); // 增行 + 删除成功标脏，拒绝删除不标脏
    }

    private sealed class FakeHardwareBinding : IStationHardwareBinding
    {
        public string ModuleId => "InternalResistance";
        public string StationName => "S1";
        public string CollectorName { get; set; } = string.Empty;
        public IReadOnlyList<IStationChannelSelection> ChannelSelections => [];
        public string PlcName { get; set; } = string.Empty;
        public int PlcStationNumber { get; set; }
        public string ScannerName { get; set; } = string.Empty;
        public string InstrumentName { get; set; } = string.Empty;
        public string AndroidDeviceName { get; set; } = string.Empty;
        public string ServoPressName { get; set; } = string.Empty;
        public IReadOnlyList<string> AvailableCollectors => [];
        public IReadOnlyList<string> AvailablePlcs => [];
        public IReadOnlyList<string> AvailableScanners => [];
        public IReadOnlyList<string> AvailableInstruments => [];
        public IReadOnlyList<string> AvailableAndroidDevices => [];
        public IReadOnlyList<string> AvailableServoPresses => [];
        public bool ShowsCollector => false;
        public bool ShowsChannels => false;
        public bool ShowsPlc => true;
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
        public double ChartFontSize { get; set; } = 12;
    }
}
