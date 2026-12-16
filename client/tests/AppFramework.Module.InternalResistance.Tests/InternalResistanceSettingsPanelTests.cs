using AppFramework.Core.Config.Model.Configuration;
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
        InternalResistanceSubStation sub = Assert.Single(parsed.SubStations);
        Assert.True(sub.Enabled);
        Assert.Equal(300, sub.AddressStart);
        Assert.Equal(1, sub.FirstChannel);
        Assert.Equal(8, sub.ChannelCount);
        Assert.Equal(300, vm.AddressStart);
        Assert.Equal(1, vm.FirstChannel);
        Assert.Equal(8, vm.ChannelCount);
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

        vm.AddressStart = 100;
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

        vm.FirstChannel = 2;
        vm.ChannelCount = 6;

        Assert.Equal(2, vm.Section.SubStations[0].FirstChannel);
        Assert.Equal(6, vm.Section.SubStations[0].ChannelCount);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Validate_ChannelWindowBeyondPhysicalLimit_ReturnsLocalizedMessage()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });
        vm.FirstChannel = 16;
        vm.ChannelCount = 16;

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
        vm.FirstChannel = 9;
        vm.ChannelCount = 16;

        Assert.NotEmpty(vm.Validate());
    }

    [Fact]
    public void LegacyMultiSubStationJson_NormalizesToSingleImplicitSubStation()
    {
        InternalResistanceStationSection legacy = new();
        legacy.SubStations =
        [
            new() { Name = "停用", Enabled = false, AddressStart = 100, FirstChannel = 1, ChannelCount = 2 },
            new() { Name = "保留", Enabled = true, AddressStart = 350, FirstChannel = 3, ChannelCount = 4 },
            new() { Name = "重复", Enabled = true, AddressStart = 500, FirstChannel = 9, ChannelCount = 4 }
        ];
        StationHardwareConfig config = new()
        {
            StationName = "S1",
            ModuleSectionJson = InternalResistanceStationSectionSerializer.Serialize(legacy)
        };
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;

        vm.Load(config, new FakeHardwareBinding(), () => changed++);

        Assert.Equal(0, changed);
        InternalResistanceSubStation sub = Assert.Single(vm.Section.SubStations);
        Assert.Equal("保留", sub.Name);
        Assert.True(sub.Enabled);
        Assert.Equal(350, vm.AddressStart);
        Assert.Equal(3, vm.FirstChannel);
        Assert.Equal(4, vm.ChannelCount);
        Assert.Empty(vm.Validate());

        InternalResistanceStationSection written = InternalResistanceStationSectionSerializer.Parse(
            vm.WriteTo(config).ModuleSectionJson);
        InternalResistanceSubStation writtenSub = Assert.Single(written.SubStations);
        Assert.Equal("保留", writtenSub.Name);
        Assert.True(writtenSub.Enabled);
        Assert.Equal(350, writtenSub.AddressStart);
    }

    [Fact]
    public void EditingBounds_ClampsBarcodeAndChannelsToPhysicalLimits()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });

        vm.BarcodeLength = 64;
        vm.FirstChannel = 64;
        vm.ChannelCount = 64;

        Assert.Equal(24, vm.BarcodeLength);
        Assert.Equal(16, vm.FirstChannel);
        Assert.Equal(16, vm.ChannelCount);
        Assert.Equal(16, vm.Section.SubStations[0].FirstChannel);
        Assert.Equal(16, vm.Section.SubStations[0].ChannelCount);
        vm.BarcodeLength = 0;
        Assert.Equal(1, vm.BarcodeLength);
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
