using System.Reflection;
using System.Text.Json;
using AppFramework.Core.Config.Model;
using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest.Tests;

/// <summary>
/// 绝缘耐压档案段 <see cref="HipotTestProfileSection"/> 的默认值与配置约束契约。
///
/// 为什么值得测：默认段由 ModuleProfileSectionRegistry.CreateDefaultSection 经
/// Activator.CreateInstance 用属性初始化器构造，仅作用于「新建档案」。若有人误改
/// 初始化器：条码规则默认非空 → 新档案即拦码；超时默认过小 → 2-3 分钟的实机流程
/// 被误判超时 NG。另锁定 ConfigRange(30,7200) 与 JSON 往返——超时字段经档案设置 UI
/// 的 NumericUpDown 编辑、由档案序列化器持久化，范围与往返任一断链都将静默失效。
/// </summary>
public sealed class HipotTestProfileSectionDefaultsTests
{
    [Fact]
    public void NewSection_HasSafeDefaults()
    {
        HipotTestProfileSection section = new();

        Assert.Equal(HipotTestContext.ModuleIdValue, section.ModuleId);
        Assert.Equal(string.Empty, section.SerialNumberPattern); // 空 = 仅要求非空条码
        Assert.Equal(600, section.OverallTimeoutSeconds);        // 默认 600s（两步各 60s + 上升/稳定余量）
    }

    [Fact]
    public void OverallTimeout_ConfigRange_IsThirtyToSevenThousandTwoHundred()
    {
        PropertyInfo property = typeof(HipotTestProfileSection)
            .GetProperty(nameof(HipotTestProfileSection.OverallTimeoutSeconds))!;
        ConfigRangeAttribute? range = property.GetCustomAttribute<ConfigRangeAttribute>();

        Assert.NotNull(range);
        Assert.Equal(30d, range!.Minimum);
        Assert.Equal(7200d, range.Maximum);
    }

    [Fact]
    public void Section_RoundTripsThroughJson()
    {
        HipotTestProfileSection section = new()
        {
            SerialNumberPattern = @"^HIP\d{6}$",
            OverallTimeoutSeconds = 900,
        };

        string json = JsonSerializer.Serialize(section);
        HipotTestProfileSection restored = JsonSerializer.Deserialize<HipotTestProfileSection>(json)!;

        Assert.Equal(HipotTestContext.ModuleIdValue, restored.ModuleId);
        Assert.Equal(@"^HIP\d{6}$", restored.SerialNumberPattern);
        Assert.Equal(900, restored.OverallTimeoutSeconds);
    }

    [Fact]
    public void ModuleId_MatchesContextConstant()
    {
        // 多态序列化判别器与工位上下文约定必须一致，否则档案段反序列化后归属丢失
        Assert.Equal(HipotTestContext.ModuleIdValue, new HipotTestProfileSection().ModuleId);
    }
}
