using System.IO;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// 硬件实例「类型变更」联动的源码契约（缺陷复现：伺服压机工位 PLC 下拉恒为空）。
///
/// 工位页的设备下拉（AvailablePlcs 等）由宿主按「实例类型 × 模块能力白名单」过滤后重建，
/// 因此实例切类型时必须回调宿主重建清单；漏掉任何一类，工位下拉就停留在旧类型的过滤结果上。
/// 典型现场：新增 PLC 行默认 Modbus-TCP，改成 Modbus-RTU 后，只允许 RTU 的伺服压机工位
/// 下拉永远为空（增删行或重开设置页才恢复）。采集器与仪器早已有该回调，唯独 PLC 漏了。
///
/// 为什么是「源码契约」而不是引用 VM 类型做行为断言：<c>AppFramework</c> 主工程目标框架为
/// <c>net10.0-windows10.0.19041.0</c>，本测试工程为 <c>net10.0-windows</c>，项目引用会被
/// NuGet 兼容性拒绝（NU1201，见 <see cref="VersionUpdateBranchContractTests"/> 同款说明）。
/// </summary>
public sealed class HardwareSettingTypeChangeLinkageTests
{
    private const string HostRelativePath = @"client\AppFramework\ViewModels\Setting\HardwareSettingViewModel.cs";
    private const string ViewRelativePath = @"client\AppFramework\View\Setting\HardwareSettingView.xaml.cs";
    private const string SettingFolderRelativePath = @"client\AppFramework\ViewModels\Setting";

    /// <summary>三类硬件实例行的类型 setter 都必须回调宿主（缺一即工位下拉不刷新）。</summary>
    [Theory]
    [InlineData("CollectorSettingItemViewModel.cs", "OnCollectorTypeChanged")]
    [InlineData("InstrumentSettingItemViewModel.cs", "OnInstrumentTypeChanged")]
    [InlineData("PlcSettingItemViewModel.cs", "OnPlcTypeChanged")]
    public void SettingItem_TypeChange_NotifiesHost(string fileName, string callback)
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), SettingFolderRelativePath, fileName));

        Assert.Contains($"_host.{callback}(this)", source, StringComparison.Ordinal);
    }

    /// <summary>新增硬件实例的默认名必须按硬件类别生成，不能绑定首个具体插件 TypeId。</summary>
    [Theory]
    [InlineData("InstrumentSectionViewModel.cs", "HSW_InstrumentDefaultNamePrefix")]
    [InlineData("PlcSectionViewModel.cs", "HSW_PlcDefaultNamePrefix")]
    [InlineData("ScanSectionViewModel.cs", "HSW_ScannerDefaultNamePrefix")]
    [InlineData("ServoPressSectionViewModel.cs", "HSW_ServoPressDefaultNamePrefix")]
    public void Section_Add_UsesGenericLocalizedDefaultNamePrefix(string fileName, string resourceKey)
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), SettingFolderRelativePath, fileName));

        Assert.Contains($"GetDefaultNamePrefix(\"{resourceKey}\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GenerateUniqueName(descriptor.TypeId", source, StringComparison.Ordinal);
    }

    /// <summary>宿主侧的 PLC 类型变更处理必须：重建全部工位设备清单 + 按模块 PLC 能力白名单判定。</summary>
    [Fact]
    public void Host_OnPlcTypeChanged_RebuildsStationOptions_WithModulePlcCapabilities()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "OnPlcTypeChanged");

        Assert.Contains("RefreshAllStationDeviceOptions()", method, StringComparison.Ordinal);
        Assert.Contains("AllowedPlcTypeIds", method, StringComparison.Ordinal);
        Assert.Contains("ResolveStationPlcName", method, StringComparison.Ordinal);
    }

    /// <summary>宿主 Android 解析只按显式名称与类型白名单命中，不能回退首台。</summary>
    [Fact]
    public void Host_ResolveStationAndroidDeviceName_RequiresExplicitAllowedMatch()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "ResolveStationAndroidDeviceName");

        Assert.Contains("AllowedAndroidDeviceTypeIds", method, StringComparison.Ordinal);
        Assert.Contains("IsAndroidDeviceTypeAllowed", method, StringComparison.Ordinal);
        Assert.Contains("?.Name ?? string.Empty", method, StringComparison.Ordinal);
        Assert.DoesNotContain("?? AndroidDevices.FirstOrDefault", method, StringComparison.Ordinal);
    }

    /// <summary>Android 改名必须刷新候选并经无联动 setter 同步工位引用。</summary>
    [Fact]
    public void Host_OnAndroidDeviceNameChanged_RefreshesOptionsAndUpdatesReference()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "OnAndroidDeviceNameChanged");

        Assert.Contains("RefreshAllStationDeviceOptions()", method, StringComparison.Ordinal);
        Assert.Contains("SetAndroidDeviceNameCore(newName)", method, StringComparison.Ordinal);
    }

    /// <summary>Android 删除只清空被删设备引用，不能改绑到另一台设备。</summary>
    [Fact]
    public void Host_FallBackStationsAndroidDevice_ClearsOnlyRemovedReference()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "FallBackStationsAndroidDevice");

        Assert.Contains("SetAndroidDeviceNameCore(string.Empty)", method, StringComparison.Ordinal);
        Assert.DoesNotContain("ResolveStationAndroidDeviceName", method, StringComparison.Ordinal);
    }

    /// <summary>Android 类型变化后按新类型重新过滤；引用不再允许时清空。</summary>
    [Fact]
    public void Host_OnAndroidDeviceTypeChanged_RebuildsOptionsAndClearsDisallowedReference()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "OnAndroidDeviceTypeChanged");

        Assert.Contains("RefreshAllStationDeviceOptions()", method, StringComparison.Ordinal);
        Assert.Contains("IsAndroidBindingAllowed", method, StringComparison.Ordinal);
        Assert.Contains("SetAndroidDeviceNameCore(string.Empty)", method, StringComparison.Ordinal);
    }

    /// <summary>普通模块候选必须为空；Android 模块候选按显式类型白名单过滤。</summary>
    [Fact]
    public void Host_RefreshStationDeviceOptions_FiltersAndroidCandidatesByExplicitWhitelist()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "RefreshStationDeviceOptions");

        Assert.Contains("station.AvailableAndroidDevices", method, StringComparison.Ordinal);
        Assert.Contains("caps?.AllowedAndroidDeviceTypeIds is { Count: > 0 }", method, StringComparison.Ordinal);
        Assert.Contains("caps.IsAndroidDeviceTypeAllowed(a.TypeId)", method, StringComparison.Ordinal);
        Assert.Contains("station.ApplyVisibility", method, StringComparison.Ordinal);
    }

    /// <summary>工位分区加载与保存必须走显式名称解析/Core setter，不得自动补首台。</summary>
    [Fact]
    public void StationSection_AndroidLoadAndSave_UseExplicitBindingPath()
    {
        string source = File.ReadAllText(Path.Combine(
            RepoRoot(), SettingFolderRelativePath, "StationSectionViewModel.cs"));

        Assert.Contains("_p.ResolveStationAndroidDeviceName(item, configuredAndroidDevice)", source, StringComparison.Ordinal);
        Assert.Contains("item.SetAndroidDeviceNameCore(androidDeviceName)", source, StringComparison.Ordinal);
        Assert.Contains("station.SetAndroidDeviceNameCore(caps?.ShowsAndroidDevice == true", source, StringComparison.Ordinal);
        Assert.Contains("AndroidDeviceName = station.AndroidDeviceName", source, StringComparison.Ordinal);
    }

    /// <summary>Android 绑定行必须由模块显式 opt-in；普通模块保持隐藏。</summary>
    [Fact]
    public void StationItem_AndroidVisibility_RequiresExplicitModuleOptIn()
    {
        string source = File.ReadAllText(Path.Combine(
            RepoRoot(), SettingFolderRelativePath, "StationSettingItemViewModel.cs"));

        Assert.Contains("ShowsAndroidDevice = capabilities?.ShowsAndroidDevice == true", source, StringComparison.Ordinal);
        Assert.Contains("IStationHardwareBinding.AvailableAndroidDevices => AvailableAndroidDevices", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Host_ClearStationBindings_AndroidRequiresExplicitOptIn()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "ClearStationBindingsNotAllowed");

        Assert.Contains("!IsAndroidBindingAllowed(station.AndroidDeviceName", method, StringComparison.Ordinal);
        Assert.Contains("capabilities?.ShowsAndroidDevice != true", source, StringComparison.Ordinal);
    }

    /// <summary>Android 页必须同时接好实例集合与添加命令，否则空状态按钮可见但不可用。</summary>
    [Fact]
    public void View_AndroidSettings_BindsItemsAndAddCommand()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), ViewRelativePath));

        Assert.Contains("vm.AndroidDevices, view => view.AndroidDevicesItemsControl.ItemsSource", source, StringComparison.Ordinal);
        Assert.Contains("vm.AddAndroidDeviceCommand, view => view.AddAndroidDeviceButton", source, StringComparison.Ordinal);
        Assert.Contains("vm.CanAdd, view => view.AddAndroidDeviceButton.IsEnabled", source, StringComparison.Ordinal);
    }

    /// <summary>Android 白名单必须是集合类型；绑定守卫还要求显式 opt-in、实例存在且类型被允许。</summary>
    [Fact]
    public void Host_AndroidBindingGuard_RequiresOptInExistingDeviceAndAllowedType()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), HostRelativePath));
        string method = ExtractMethodBody(source, "IsAndroidBindingAllowed");
        string genericGuard = ExtractMethodBody(source, "IsBindingAllowed");

        Assert.Contains("IReadOnlyCollection<string>? allowed", genericGuard, StringComparison.Ordinal);
        Assert.Contains("capabilities?.ShowsAndroidDevice != true", method, StringComparison.Ordinal);
        Assert.Contains("capabilities.IsAndroidDeviceTypeAllowed(typeId)", method, StringComparison.Ordinal);
        Assert.Contains("return false;", method, StringComparison.Ordinal);
    }

    /// <summary>取方法签名到下一个成员文档注释之间的片段（足以覆盖方法体）。</summary>
    private static string ExtractMethodBody(string source, string methodName)
    {
        int start = source.IndexOf($"void {methodName}(", StringComparison.Ordinal);
        if (start < 0)
        {
            start = source.IndexOf($"string {methodName}(", StringComparison.Ordinal);
        }
        if (start < 0)
        {
            start = source.IndexOf($"bool {methodName}(", StringComparison.Ordinal);
        }
        if (start < 0)
        {
            start = source.IndexOf($"List<string> {methodName}(", StringComparison.Ordinal);
        }
        Assert.True(start >= 0, $"{methodName} 未在宿主 VM 中定义");

        int end = source.IndexOf("/// <summary>", start, StringComparison.Ordinal);
        return end > start ? source[start..end] : source[start..];
    }

    /// <summary>仓库根：从测试输出目录向上查找（…\client\tests\…\bin\Debug\net10.0-windows → 根）。</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "client", "AppFramework", "AppFramework.csproj")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"未能从 {AppContext.BaseDirectory} 向上定位仓库根（client\\AppFramework\\AppFramework.csproj）");
    }
}
