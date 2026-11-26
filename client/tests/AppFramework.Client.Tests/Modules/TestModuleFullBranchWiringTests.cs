using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AppFramework.Client.Tests.Modules;

/// <summary>
/// 分支物理裁剪接线契约（需求3）：模块 DLL 只有在 <c>AppFramework.csproj</c> 里被条件引用时
/// 才会复制到输出目录，而工位设置的「测试类型」下拉只认 <c>TestModules.All</c> 从输出目录
/// 扫描到的模块。新模块若只接到某个专属 family 而漏了 full，本机默认构建（BranchFamily
/// 缺省 = full）与「综合测试平台」安装包就会永远缺这一项——且启动期零命中守护不会报错
/// （其它模块仍在，发现数量不为 0），只能靠人肉发现下拉里少了一项。
///
/// 因此这里对源码做文本/XML 级断言：<c>TestModules</c> 兜底清单里的每个模块 UI 工程，
/// 其 ProjectReference 所在 ItemGroup 的分支条件都必须包含 full。
/// </summary>
public sealed class TestModuleFullBranchWiringTests
{
    private const string CsprojRelativePath = @"client\AppFramework\AppFramework.csproj";
    private const string ModuleListRelativePath = @"client\AppFramework\Extensions\TestModules.cs";

    [Fact]
    public void EveryRegisteredModuleUi_IsReferencedByFullBranch()
    {
        string repoRoot = RepoRoot();
        IReadOnlyList<string> modules = ReadModuleAssemblyNames(Path.Combine(repoRoot, ModuleListRelativePath));
        Assert.NotEmpty(modules);

        XDocument csproj = XDocument.Load(Path.Combine(repoRoot, CsprojRelativePath));

        List<string> missing = [.. modules.Where(module => !IsReferencedWithFullBranch(csproj, module))];

        Assert.True(
            missing.Count == 0,
            $"以下模块 UI 工程未接入 full 分支（工位设置「测试类型」下拉在默认构建/综合平台包中将选不到）：{string.Join(", ", missing)}");
    }

    [Theory]
    [InlineData("AppFramework.Hardware.PLC.Keyence")]
    [InlineData("AppFramework.Hardware.Instrument.TH2518A30")]
    [InlineData("AppFramework.Hardware.Instrument.TH2518A30.UI")]
    [InlineData("AppFramework.Hardware.PLC.UI")]
    [InlineData("AppFramework.Hardware.Instrument.Keithley2602")]
    [InlineData("AppFramework.Hardware.Instrument.Keithley2602.UI")]
    [InlineData("AppFramework.Hardware.Instrument.LcrSerial")]
    [InlineData("AppFramework.Hardware.Instrument.LcrSerial.UI")]
    [InlineData("AppFramework.Module.InternalResistance.UI")]
    [InlineData("AppFramework.Module.InsulationResistance.UI")]
    [InlineData("AppFramework.Module.Capacitance.UI")]
    [InlineData("AppFramework.Module.EcgResistance.UI")]
    public void ResistanceProjects_AreReferencedOnlyByFullCompatibleGroups(string projectName)
    {
        XDocument csproj = XDocument.Load(Path.Combine(RepoRoot(), CsprojRelativePath));
        string expectedFile = projectName + ".csproj";
        List<string> conditions = [.. csproj.Root!
            .Elements("ItemGroup")
            .SelectMany(group => group.Elements("ProjectReference")
                .Where(reference => (reference.Attribute("Include")?.Value ?? string.Empty)
                    .EndsWith(expectedFile, StringComparison.OrdinalIgnoreCase))
                .Select(_ => group.Attribute("Condition")?.Value ?? string.Empty))];

        Assert.Contains(conditions,
            condition => condition.Contains("'full'", StringComparison.Ordinal)
                && condition.Contains("'resistance'", StringComparison.Ordinal));
        Assert.DoesNotContain(conditions, IsExclusiveFamilyGroup);
    }

    private static bool IsExclusiveFamilyGroup(string condition)
    {
        string[] exclusiveFamilies = ["'torque'", "'hipot'", "'servopress'"];
        return exclusiveFamilies.Any(family => condition.Contains(family, StringComparison.Ordinal))
            && !condition.Contains("'full'", StringComparison.Ordinal)
            && !condition.Contains("'resistance'", StringComparison.Ordinal);
    }

    /// <summary>模块程序集名 → 是否存在 Include 以「模块名.csproj」结尾、且条件含 full 的 ProjectReference。</summary>
    private static bool IsReferencedWithFullBranch(XDocument csproj, string moduleAssemblyName)
    {
        string expectedFile = moduleAssemblyName + ".csproj";

        return csproj.Root!
            .Elements("ItemGroup")
            .SelectMany(group => group.Elements("ProjectReference")
                .Where(reference => (reference.Attribute("Include")?.Value ?? string.Empty)
                    .EndsWith(expectedFile, StringComparison.OrdinalIgnoreCase))
                .Select(_ => group.Attribute("Condition")?.Value ?? string.Empty))
            .Any(condition => condition.Contains("'full'", StringComparison.Ordinal));
    }

    /// <summary>从 TestModules 的兜底清单里取模块程序集名（与运行期扫描的命名约定一致）。</summary>
    private static IReadOnlyList<string> ReadModuleAssemblyNames(string sourcePath)
    {
        string source = File.ReadAllText(sourcePath);
        return [.. Regex.Matches(source, @"""AppFramework\.Module\.[A-Za-z0-9.]+?\.UI""")
            .Select(match => match.Value.Trim('"'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.Ordinal)];
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, CsprojRelativePath)))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"未能从 {AppContext.BaseDirectory} 向上定位仓库根（{CsprojRelativePath}）");
    }
}
