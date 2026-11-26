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

        vm.Load(config, null!, () => changed++);
        config = vm.WriteTo(config);

        InternalResistanceStationSection parsed =
            InternalResistanceStationSectionSerializer.Parse(config.ModuleSectionJson);
        Assert.Equal(2, parsed.SubStations.Count);
        Assert.Equal(0, changed); // 打开面板不是用户改动：载入期不得标脏
    }

    [Fact]
    public void Load_DoesNotReportChange_ButEditingDoes()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;

        vm.Load(new StationHardwareConfig(), null!, () => changed++);

        // 载入期抑制 changed：宿主不会因「打开面板」就启用保存
        Assert.Equal(0, changed);

        vm.SubStations[1].AddressStart = 100;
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
        vm.Load(new StationHardwareConfig(), null!, () => changed++);

        vm.SubStations[1].FirstChannel = 9;
        vm.SubStations[1].ChannelCount = 6;

        Assert.Equal(9, vm.Section.SubStations[1].FirstChannel);
        Assert.Equal(6, vm.Section.SubStations[1].ChannelCount);
        // 右子站 FirstChannel 默认即 9（同值赋值不标脏），只有 ChannelCount 是真实变更；
        // 载入期不再贡献计数
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Validate_OverlappingWindows_ReturnsLocalizedMessage()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), null!, () => { });
        vm.SubStations[1].FirstChannel = 8;

        IReadOnlyList<string> errors = vm.Validate();

        Assert.Contains(errors, e => e.Contains("通道", StringComparison.Ordinal) || e.Contains("channel", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Defaults_ReturnsEmpty()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), null!, () => { });

        Assert.Empty(vm.Validate());
    }

    [Fact]
    public void Validate_WindowBeyond16Channels_IsRejected()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), null!, () => { });
        vm.SubStations[1].FirstChannel = 40;

        Assert.NotEmpty(vm.Validate());
    }

    [Fact]
    public void AddSubStation_AppendsRow_AndReportsUnavailableChannelWindow()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        int changed = 0;
        vm.Load(new StationHardwareConfig(), null!, () => changed++);

        InternalResistanceSubStationRowViewModel added = vm.AddSubStation();

        Assert.Equal(3, vm.SubStations.Count);
        Assert.Equal(3, vm.Section.SubStations.Count);
        Assert.Same(added, vm.SubStations[2]);
        Assert.Equal(added.AddressStart, vm.Section.SubStations[2].AddressStart);
        Assert.Equal(added.FirstChannel, vm.Section.SubStations[2].FirstChannel);
        Assert.NotEmpty(vm.Validate()); // 16 通道已由默认两侧占满，不得伪造重叠的第三窗口
        Assert.Equal(1, changed); // 结构变更（增行）必须标脏
    }

    [Fact]
    public void EditingBounds_ClampsBarcodeAndChannelsToPhysicalLimits()
    {
        InternalResistanceStationSettingsPanelViewModel vm = new();
        vm.Load(new StationHardwareConfig(), null!, () => { });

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
        vm.Load(new StationHardwareConfig(), null!, () => changed++);

        Assert.True(vm.RemoveSubStation(vm.SubStations[1]));
        Assert.Single(vm.SubStations);
        Assert.Single(vm.Section.SubStations);
        Assert.False(vm.RemoveSubStation(vm.SubStations[0]));
        Assert.Single(vm.Section.SubStations);
        Assert.Empty(vm.Validate());
        Assert.Equal(1, changed); // 只删除成功那次标脏，拒绝删除不标脏
    }
}
