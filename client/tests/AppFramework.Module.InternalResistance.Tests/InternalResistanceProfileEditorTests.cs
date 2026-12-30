using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Setting;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceProfileEditorTests
{
    [Fact]
    public void LoadNull_CreatesValidDefaultSection()
    {
        InternalResistanceProfileSectionEditorViewModel vm = new();
        vm.Load(null, () => { });

        Assert.IsType<InternalResistanceProfileSection>(vm.Section);
        Assert.Equal(16, vm.Channels.Count);
        Assert.Empty(InternalResistanceSectionValidator.ValidateProfile((InternalResistanceProfileSection)vm.Section));
    }

    [Fact]
    public void EditingChannel_RaisesChanged_AndWritesBack()
    {
        InternalResistanceProfileSectionEditorViewModel vm = new();
        int changed = 0;
        vm.Load(new InternalResistanceProfileSection(), () => changed++);

        vm.Channels[0].RangeText = "[10,42]";

        Assert.Equal("[10,42]", ((InternalResistanceProfileSection)vm.Section!).Channels[0].RangeText);
        Assert.Equal(42, ((InternalResistanceProfileSection)vm.Section!).Channels[0].UpperLimit);
        Assert.True(changed > 0);
    }

    [Fact]
    public void EditingChannelCorrection_RaisesChanged_AndWritesBack()
    {
        InternalResistanceProfileSectionEditorViewModel vm = new();
        int changed = 0;
        vm.Load(new InternalResistanceProfileSection(), () => changed++);

        vm.Channels[0].CorrectionB = -1.25;

        Assert.Equal(-1.25, ((InternalResistanceProfileSection)vm.Section!).Channels[0].CorrectionB);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void ChannelCountIncrease_AppendsRows_WithFactoryDefaults_AndClampsAt16()
    {
        InternalResistanceProfileSectionEditorViewModel vm = new();
        vm.Load(new InternalResistanceProfileSection
        {
            ChannelCount = 1,
            Channels = InternalResistanceProfileSection.CreateDefaultChannels(1)
        }, () => { });

        vm.ChannelCount = 20;

        Assert.Equal(16, vm.Channels.Count);
        Assert.Equal(16, ((InternalResistanceProfileSection)vm.Section!).Channels.Count);
        Assert.All(vm.Channels, row => Assert.True(row.Enabled));
    }

    [Fact]
    public void EditingNgRetryCount_WritesBack_AndClamps()
    {
        InternalResistanceProfileSectionEditorViewModel vm = new();
        int changed = 0;
        vm.Load(new InternalResistanceProfileSection(), () => changed++);

        vm.NgRetryCount = 4;

        Assert.Equal(4, ((InternalResistanceProfileSection)vm.Section!).NgRetryCount);
        Assert.Equal(1, changed);
        vm.NgRetryCount = 99;
        Assert.Equal(10, vm.NgRetryCount);
        Assert.Equal(10, ((InternalResistanceProfileSection)vm.Section!).NgRetryCount);
        vm.NgRetryCount = -1;
        Assert.Equal(0, vm.NgRetryCount);
        Assert.Equal(0, ((InternalResistanceProfileSection)vm.Section!).NgRetryCount);
    }
}
