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

    /// <summary>取方法签名到下一个成员文档注释之间的片段（足以覆盖方法体）。</summary>
    private static string ExtractMethodBody(string source, string methodName)
    {
        int start = source.IndexOf($"void {methodName}(", StringComparison.Ordinal);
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
