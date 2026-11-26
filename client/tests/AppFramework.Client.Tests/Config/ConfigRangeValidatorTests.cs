using System.Reflection;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// <see cref="ConfigRange"/> 注解体系的纯逻辑护栏：<see cref="ConfigRangeValidator"/> 的范围判定/递归扫描、
/// <see cref="ConfigRangeResolver"/> 的默认值回退链，以及注解的小数位/步进声明回退。
///
/// 为什么值得测：注解是上下限/默认值/小数位/步进的单一真源，UI 标记扩展与 ConfigManager 校验都读它。
/// 一旦回退链或递归扫描回归，现场表现是「静默放行越界配置」或「ResetToDefault 与提示默认值不一致」，
/// 难以在 UI 冒烟里稳定复现，故沉淀为本地确定性单测（G1-7）。
/// </summary>
public sealed class ConfigRangeValidatorTests
{
    // ===== 范围判定 =====

    [Fact]
    public void AnnotatedProperty_BelowMinimum_ReturnsError()
    {
        var errors = ConfigRangeValidator.Validate(new RangeConfig { BelowMin = -1 }).ToList();

        Assert.Contains(errors, e => e.Contains(nameof(RangeConfig.BelowMin)));
    }

    [Fact]
    public void AnnotatedProperty_AboveMaximum_ReturnsError()
    {
        var errors = ConfigRangeValidator.Validate(new RangeConfig { AboveMax = 101 }).ToList();

        Assert.Contains(errors, e => e.Contains(nameof(RangeConfig.AboveMax)));
    }

    [Fact]
    public void UnAnnotatedProperty_OutOfAnyBounds_Skipped()
    {
        // NotAnnotated 远超任何合理范围但没有 [ConfigRange]：类型极值无实际约束意义，应跳过不报错
        var errors = ConfigRangeValidator.Validate(new RangeConfig { NotAnnotated = 999_999 }).ToList();

        Assert.DoesNotContain(errors, e => e.Contains(nameof(RangeConfig.NotAnnotated)));
    }

    [Fact]
    public void AllInRange_ReturnsNoErrors()
    {
        var errors = ConfigRangeValidator.Validate(new RangeConfig()).ToList();

        Assert.Empty(errors);
    }

    [Fact]
    public void MultipleProperties_OutOfRange_ReturnsMultipleErrors()
    {
        var errors = ConfigRangeValidator.Validate(new RangeConfig { BelowMin = -5, AboveMax = 200 }).ToList();

        Assert.Equal(2, errors.Count);
    }

    // ===== 默认值回退链：注解 DefaultValue → 初始化器值 → default(T) =====

    [Fact]
    public void DefaultValue_Annotated_ReturnsAnnotatedValue()
    {
        double def = ResolveDefault<DefaultConfig>(nameof(DefaultConfig.WithAnnotatedDefault));

        Assert.Equal(42d, def);
    }

    [Fact]
    public void DefaultValue_NoAnnotationButHasInitializer_ReturnsInitializerValue()
    {
        double def = ResolveDefault<DefaultConfig>(nameof(DefaultConfig.WithInitializer));

        Assert.Equal(77d, def);
    }

    [Fact]
    public void DefaultValue_NoAnnotationNoInitializer_ReturnsTypeDefault()
    {
        double intDef = ResolveDefault<DefaultConfig>(nameof(DefaultConfig.NoInitializer));
        double doubleDef = ResolveDefault<DefaultConfig>(nameof(DefaultConfig.WithDoubleInitializer));

        Assert.Equal(0d, intDef);          // int 无初始化器 → 0
        Assert.Equal(3.5d, doubleDef);     // double 有初始化器 → 3.5
    }

    // ===== 小数位 / 步进：未声明回退 null，声明回传对应值 =====

    [Fact]
    public void DecimalPlacesAndIncrement_Declared_ReturnValues()
    {
        ConfigRangeAttribute range = RangeOf<DecimalConfig>(nameof(DecimalConfig.Declared));

        Assert.True(range.HasDecimalPlaces);
        Assert.Equal(2, range.DecimalPlaces);
        Assert.True(range.HasIncrement);
        Assert.Equal(0.5d, range.Increment);
    }

    [Fact]
    public void DecimalPlacesAndIncrement_Undeclared_ReturnSentinel()
    {
        // C# 注解不支持可空值类型，未声明维度以哨兵表达：小数位 -1、步进 NaN
        ConfigRangeAttribute range = RangeOf<DecimalConfig>(nameof(DecimalConfig.Undeclared));

        Assert.False(range.HasDecimalPlaces);
        Assert.Equal(ConfigRangeAttribute.NoDecimalPlaces, range.DecimalPlaces);
        Assert.False(range.HasIncrement);
        Assert.True(double.IsNaN(range.Increment));
    }

    // ===== 递归扫描：嵌套对象与集合元素内带注解的 numeric 属性也要被扫到 =====

    [Fact]
    public void NestedObject_OutOfRange_IsDetected()
    {
        var config = new NestedConfig { Child = new ChildConfig { Value = 99 } };

        var errors = ConfigRangeValidator.Validate(config).ToList();

        Assert.Contains(errors, e => e.Contains(nameof(ChildConfig.Value)));
    }

    [Fact]
    public void CollectionElement_OutOfRange_IsDetected()
    {
        var config = new NestedConfig
        {
            Child = new ChildConfig { Value = 5 },
            Items = [new ChildConfig { Value = 8 }, new ChildConfig { Value = 99 }],
        };

        var errors = ConfigRangeValidator.Validate(config).ToList();

        // 列表内越界元素（Value=99）应被检出；Value=5 / 8 在范围内不报错
        Assert.Single(errors);
        Assert.Contains(nameof(ChildConfig.Value), errors[0]);
    }

    [Fact]
    public void Recursive_CycleDoesNotHang()
    {
        // 自引用不应导致无限递归/栈溢出（Validator 有引用集防环 + 深度上限）
        var a = new CycleConfig();
        a.Next = a;

        var errors = ConfigRangeValidator.Validate(a).ToList();

        Assert.Empty(errors);
    }

    // ===== 反射辅助：解析默认值 / 取注解 =====

    private static double ResolveDefault<T>(string propertyName)
    {
        Type type = typeof(T);
        PropertyInfo prop = type.GetProperty(propertyName)!;
        ConfigRangeAttribute? range = prop.GetCustomAttribute<ConfigRangeAttribute>();
        return ConfigRangeResolver.ResolveDefaultValue(type, prop, range);
    }

    private static ConfigRangeAttribute RangeOf<T>(string propertyName)
        => typeof(T).GetProperty(propertyName)!.GetCustomAttribute<ConfigRangeAttribute>()!;

    // ===== 测试用配置类型 =====

    public sealed class RangeConfig
    {
        [ConfigRange(0, 100)]
        public int InRange { get; set; } = 50;

        [ConfigRange(0, 100)]
        public int BelowMin { get; set; } = 0;

        [ConfigRange(0, 100)]
        public int AboveMax { get; set; } = 50;

        public int NotAnnotated { get; set; } = 0;
    }

    public sealed class DefaultConfig
    {
        [ConfigRange(0, 100, DefaultValue = 42)]
        public int WithAnnotatedDefault { get; set; } = 10;

        [ConfigRange(0, 100)]
        public int WithInitializer { get; set; } = 77;

        [ConfigRange(0, 100)]
        public int NoInitializer { get; set; }

        [ConfigRange(0, 10)]
        public double WithDoubleInitializer { get; set; } = 3.5;
    }

    public sealed class DecimalConfig
    {
        [ConfigRange(0, 100, DecimalPlaces = 2, Increment = 0.5)]
        public int Declared { get; set; }

        [ConfigRange(0, 100)]
        public int Undeclared { get; set; }
    }

    public sealed class NestedConfig
    {
        public ChildConfig Child { get; set; } = new();

        public List<ChildConfig> Items { get; set; } = [];
    }

    public sealed class ChildConfig
    {
        [ConfigRange(0, 10)]
        public int Value { get; set; }
    }

    public sealed class CycleConfig
    {
        public CycleConfig? Next { get; set; }
    }
}
