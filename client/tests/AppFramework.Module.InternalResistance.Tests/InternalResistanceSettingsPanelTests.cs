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
        Assert.Equal(19, parsed.BarcodeLength);
        Assert.Equal(19, vm.BarcodeLength);
        Assert.Equal(0, changed); // 打开面板不是用户改动：载入期不得标脏
    }

    [Fact]
    public void Load_DoesNotReportChange_ButEditingDoes()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;

        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => changed++);

        Assert.Equal(0, changed);

        vm.BarcodeLength = 24;
        Assert.Equal(1, changed);

        vm.BarcodeLength = 24; // 同值赋值不重复标脏
        Assert.Equal(1, changed);
    }

    [Fact]
    public void TimestampFallback_Toggle_WritesBackMarksDirtyAndPersists()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        StationHardwareConfig config = new();
        int changed = 0;
        vm.Load(config, new FakeHardwareBinding(), () => changed++);

        Assert.True(vm.TimestampFallbackWhenBarcodeEmpty);

        vm.TimestampFallbackWhenBarcodeEmpty = false;

        Assert.False(vm.Section.TimestampFallbackWhenBarcodeEmpty);
        Assert.Equal(1, changed);
        InternalResistanceStationSection parsed =
            InternalResistanceStationSectionSerializer.Parse(vm.WriteTo(config).ModuleSectionJson);
        Assert.False(parsed.TimestampFallbackWhenBarcodeEmpty);

        vm.TimestampFallbackWhenBarcodeEmpty = false; // 同值赋值不重复标脏
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Validate_Defaults_ReturnsEmpty()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });

        Assert.Empty(vm.Validate());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(24)]
    public void Validate_BarcodeLengthWithinRange_ReturnsEmpty(int length)
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });
        vm.BarcodeLength = length;

        Assert.Empty(vm.Validate());
    }

    [Fact]
    public void LegacyMultiSubStationJson_NormalizesToSingleImplicitSubStation()
    {
        InternalResistanceStationSection legacy = new();
        legacy.SubStations =
        [
            new() { Name = "停用", Enabled = false },
            new() { Name = "保留", Enabled = true },
            new() { Name = "重复", Enabled = true }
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
        Assert.Empty(vm.Validate());

        InternalResistanceStationSection written = InternalResistanceStationSectionSerializer.Parse(
            vm.WriteTo(config).ModuleSectionJson);
        InternalResistanceSubStation writtenSub = Assert.Single(written.SubStations);
        Assert.Equal("保留", writtenSub.Name);
        Assert.True(writtenSub.Enabled);
    }

    [Fact]
    public void EditingBounds_ClampsBarcodeToPhysicalLimits()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), new FakeHardwareBinding(), () => { });

        vm.BarcodeLength = 64;

        Assert.Equal(24, vm.BarcodeLength);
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
