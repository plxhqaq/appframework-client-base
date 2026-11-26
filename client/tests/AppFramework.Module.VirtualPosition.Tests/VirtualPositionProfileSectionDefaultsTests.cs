using System.Reflection;
using System.Text.Json;
using AppFramework.Module.VirtualPosition.Models;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 虚位档案段 <see cref="VirtualPositionProfileSection"/> 的两项契约：
/// ① 速度默认值安全下限（与扭力同口径，新建档案生效）；
/// ② 历史遗留测试类型/下降沿/疲劳循环字段已彻底移除（下降沿/拐点判定全面转入数据链）。
///
/// 为什么值得测：这些字段是状态机/编辑器/数据链都不再引用的死配置，删除后若被重新引入
/// 或残留，会误导用户去配不生效的选项；而旧档案 JSON 里可能仍带着这三个已删字段，
/// System.Text.Json 默认忽略未知成员，须能安全读取（不迁移、不报错）。纯内存、确定性。
/// </summary>
public sealed class VirtualPositionProfileSectionDefaultsTests
{
    [Fact]
    public void NewSection_SpeedDefaults_AreOneRpm()
    {
        VirtualPositionProfileSection section = new();

        Assert.Equal(1d, section.SpeedPos);
        Assert.Equal(1d, section.SpeedNeg);
        Assert.Equal(1d, section.SpaceSpeedPos);
        Assert.Equal(1d, section.SpaceSpeedNeg);
    }

    [Theory]
    [InlineData("TestType")]
    [InlineData("DescendingInflectionEnable")]
    [InlineData("FatigueCycleCount")]
    public void LegacyFields_AreRemoved(string propertyName)
    {
        PropertyInfo? property = typeof(VirtualPositionProfileSection)
            .GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        Assert.Null(property);
    }

    [Fact]
    public void LegacyTestTypeEnum_IsRemoved()
    {
        Type? enumType = typeof(VirtualPositionProfileSection).Assembly
            .GetType("AppFramework.Module.VirtualPosition.Models.VirtualPositionTestType");
        Assert.Null(enumType);
    }

    [Fact]
    public void Deserialize_OldJsonWithRemovedFields_IsIgnored()
    {
        // 旧档案样例：仍带已删除的三个字段；System.Text.Json 默认忽略未知成员，应安全读取
        const string legacyJson = """
            {
              "ModuleId": "VirtualPosition",
              "SpeedPos": 5,
              "TestType": 1,
              "DescendingInflectionEnable": true,
              "FatigueCycleCount": 3
            }
            """;

        VirtualPositionProfileSection? section =
            JsonSerializer.Deserialize<VirtualPositionProfileSection>(legacyJson);

        Assert.NotNull(section);
        Assert.Equal(5d, section!.SpeedPos);
        // 其余速度未被旧 JSON 覆盖 → 仍取字段初始化默认 1
        Assert.Equal(1d, section.SpaceSpeedPos);
    }

    [Fact]
    public void DecimalFields_RoundTripThreePlaces()
    {
        // 档案 UI 新样式将小数精度定到 3 位（SettingDecimalNumberUpDownStyle.DecimalPlaces=3），
        // 需验证模型 + System.Text.Json（生产档案序列化器）能保存这 3 位，避免“能输入不能保存”的错差。
        VirtualPositionProfileSection section = new()
        {
            SpeedPos = 1.234,
            SpeedNeg = 2.345,
            SpaceSpeedPos = 0.567,
            SpaceSpeedNeg = 3.891,
            AngleLow = -45.123,
            AngleHigh = 170.456,
            BackPauseTime = 1.789,
            WaitTime = 0.001,
            TorqueLimitLow = 0.555,
            TorqueLimitHigh = 100.999,
            TorqueLimitPercentLow = 0.912,
            TorqueLimitPercentHigh = 1.098,
            PositionChangeTorqueGo = 12.345,
            PositionChangePositionGo = 0.001,
            PositionChangeXTheoryPositionGo = 98.765,
            StartCheckTorqueZero = 0.111,
            StartCheckAngleZero = 2.222,
            StartCheckTorqueTestStart = 3.333,
        };

        string json = JsonSerializer.Serialize(section);
        VirtualPositionProfileSection restored = JsonSerializer.Deserialize<VirtualPositionProfileSection>(json)!;

        Assert.Equal(1.234, restored.SpeedPos, 3);
        Assert.Equal(2.345, restored.SpeedNeg, 3);
        Assert.Equal(0.567, restored.SpaceSpeedPos, 3);
        Assert.Equal(3.891, restored.SpaceSpeedNeg, 3);
        Assert.Equal(-45.123, restored.AngleLow, 3);
        Assert.Equal(170.456, restored.AngleHigh, 3);
        Assert.Equal(1.789, restored.BackPauseTime, 3);
        Assert.Equal(0.001, restored.WaitTime, 3);
        Assert.Equal(0.555, restored.TorqueLimitLow, 3);
        Assert.Equal(100.999, restored.TorqueLimitHigh, 3);
        Assert.Equal(0.912, restored.TorqueLimitPercentLow, 3);
        Assert.Equal(1.098, restored.TorqueLimitPercentHigh, 3);
        Assert.Equal(12.345, restored.PositionChangeTorqueGo, 3);
        Assert.Equal(0.001, restored.PositionChangePositionGo, 3);
        Assert.Equal(98.765, restored.PositionChangeXTheoryPositionGo, 3);
        Assert.Equal(0.111, restored.StartCheckTorqueZero, 3);
        Assert.Equal(2.222, restored.StartCheckAngleZero, 3);
        Assert.Equal(3.333, restored.StartCheckTorqueTestStart, 3);
    }

    [Theory]
    [InlineData("SpaceTimes")]
    [InlineData("ReductionRatioNumerator")]
    [InlineData("ReductionRatioDenominator")]
    public void IntegerFields_RemainIntType(string propertyName)
    {
        // UI 样式上为这三个字段显式声明 DecimalPlaces=0 Increment=1（避免小数步进入 int 属性），
        // 模型也须保持 int 类型，与档案 UI 约一致。
        PropertyInfo property = typeof(VirtualPositionProfileSection).GetProperty(propertyName)!;
        Assert.Same(typeof(int), property.PropertyType);
    }
}
