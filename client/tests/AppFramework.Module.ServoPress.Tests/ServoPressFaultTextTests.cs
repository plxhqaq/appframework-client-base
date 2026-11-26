// ============================================================================
//  文件：ServoPressFaultTextTests.cs
//  说明：故障码中文显示断言（需求3：故障码要尽量显示中文）。
//        现场痛点是 resx 缺键时 Lookup 回退枚举名，屏幕上直接出现英文
//        （如 "ExceedingTheUpperSoftLimit"）。这里锁定四件事：
//          1. 0 显示「无故障」；
//          2. 已定义码显示「码 + 中文」，且不含任何 ASCII 字母；
//          3. 未定义码显示「未知故障码 N」，不是裸数字也不是空串；
//          4. 枚举每个码位在中英文两套 resx 里都有对应键（防再次漏键）。
// ============================================================================

using System.Reflection;
using System.Text.RegularExpressions;
using AppFramework.Core.Internationalization;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary><see cref="ServoPressEnumText.ToFaultDisplayText"/> 的文案与资源覆盖断言。</summary>
public sealed class ServoPressFaultTextTests
{
    /// <summary>仓库根锚文件（仓库根无 .sln，用宿主导项目定位）</summary>
    private const string RootAnchorRelativePath = @"client\AppFramework\AppFramework.csproj";

    /// <summary>两套 resx 相对仓库根的路径（中 / 英）</summary>
    private static readonly string[] ResourceRelativePaths =
    [
        @"client\AppFramework.Resources\Internationalization\Language\LanguageResource.resx",
        @"client\AppFramework.Resources\Internationalization\Language\LanguageResource.en-US.resx",
    ];

    [Fact]
    public void ZeroCode_ShowsNoFault()
    {
        Assert.Equal(LanguageManager.Instance["SP_Enum_Fault_None"], ServoPressEnumText.ToFaultDisplayText(0));
    }

    [Theory]
    [InlineData(1)]  // 超出上限位软限
    [InlineData(9)]  // 任务暂停
    [InlineData(14)] // 自动运行中切换手动
    [InlineData(18)] // 触发全局压力保护
    [InlineData(40)] // 步序压力过大
    [InlineData(51)] // 卡控状态下启动
    public void DefinedCode_ShowsCodeAndChinese(int code)
    {
        string text = ServoPressEnumText.ToFaultDisplayText(code);

        Assert.StartsWith(code.ToString(), text, StringComparison.Ordinal);
        // 出现 ASCII 字母即为回退到枚举名（英文常量），现场不可接受
        Assert.False(
            Regex.IsMatch(text, "[A-Za-z]"),
            $"故障码 {code} 的显示文本含英文枚举名：{text}");
    }

    [Fact]
    public void UndefinedCode_ShowsUnknownPlaceholder()
    {
        string text = ServoPressEnumText.ToFaultDisplayText(99);

        Assert.Contains("99", text, StringComparison.Ordinal);
        // 不得是裸码值，也不得为空（空会让界面出现空白格子）
        Assert.NotEqual("99", text);
        Assert.False(string.IsNullOrWhiteSpace(text));
    }

    [Fact]
    public void EveryEnumMember_HasResxKeyInBothLanguages()
    {
        // FaultResourceKeys 是私有静态字典：反射取用，避免为测试放宽可见性
        FieldInfo? field = typeof(ServoPressEnumText)
            .GetField("FaultResourceKeys", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);

        IReadOnlyDictionary<ServoDriverErrorCode, string> map =
            Assert.IsAssignableFrom<IReadOnlyDictionary<ServoDriverErrorCode, string>>(field!.GetValue(null));

        string repoRoot = RepoRoot();
        foreach (string relativePath in ResourceRelativePaths)
        {
            string source = File.ReadAllText(Path.Combine(repoRoot, relativePath));
            foreach ((ServoDriverErrorCode code, string key) in map)
            {
                Assert.True(
                    source.Contains($"name=\"{key}\"", StringComparison.Ordinal),
                    $"{relativePath} 缺少故障码 {code}（{(int)code}）的资源键 {key}");
            }
        }
    }

    [Fact]
    public void EveryEnumMember_ResolvesToNonEnumNameText()
    {
        foreach (ServoDriverErrorCode code in Enum.GetValues<ServoDriverErrorCode>())
        {
            string text = code.ToDisplayText();

            // 空串 = 字典表未登记；等于枚举名 = resx 缺键回退
            Assert.False(string.IsNullOrWhiteSpace(text), $"故障码 {code} 未登记字典表");
            Assert.NotEqual(code.ToString(), text);
        }
    }

    /// <summary>仓库根：从测试输出目录向上查找（以 client\AppFramework\AppFramework.csproj 为锚，仓库根无 .sln）。</summary>
    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, RootAnchorRelativePath)))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未找到仓库根（以 client\\AppFramework\\AppFramework.csproj 为锚）");
    }
}
