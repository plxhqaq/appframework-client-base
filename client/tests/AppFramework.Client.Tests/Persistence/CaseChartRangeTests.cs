using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// <see cref="CaseChartRange"/> 的语义：批量导出「固定图表显示范围」怎么套到模块声明的规格上。
///
/// 值得测的原因：
///   · 自动缩放（默认）必须原样保留模块声明 —— 截图要求看到整条曲线，不能被悄悄改成固定；
///   · 固定模式必须同时覆盖四个边界 <b>并关掉 AutoScaleRange</b>，只改边界不关自动缩放
///     等于没改（两个后端都是「自动缩放为真才按数据重算」）；
///   · 上下限填反/相等要判为不可用（零宽轴会让渲染后端出错），且此时不能污染模块声明。
/// </summary>
public sealed class CaseChartRangeTests
{
    /// <summary>模块声明的规格：老程序 InitChart 的兜底范围 + 自动缩放（用同一实例断言「原样返回」）</summary>
    private static readonly CaseChartSpec Declared = new(
        Title: "标题",
        XTitle: "角度",
        YTitle: "扭矩",
        XMin: -5d,
        XMax: 180d,
        YMin: -150d,
        YMax: 150d,
        AutoScaleRange: true);

    [Fact]
    public void Apply_Fixed_OverridesAllBoundsAndTurnsOffAutoScale()
    {
        CaseChartSpec applied = new CaseChartRange(CaseChartRangeMode.Fixed, 0d, 90d, -50d, 60d).Apply(Declared);

        Assert.Equal(0d, applied.XMin);
        Assert.Equal(90d, applied.XMax);
        Assert.Equal(-50d, applied.YMin);
        Assert.Equal(60d, applied.YMax);
        Assert.False(applied.AutoScaleRange);
    }

    [Fact]
    public void Apply_Fixed_KeepsEverythingElseFromDeclaredSpec()
    {
        // 只覆盖范围：标题/轴名/画布/曲线仍是模块声明，避免把规格的其它字段清空
        CaseChartSpec applied = new CaseChartRange(CaseChartRangeMode.Fixed, 0d, 90d, -50d, 60d).Apply(Declared);

        Assert.Equal(Declared.Title, applied.Title);
        Assert.Equal(Declared.XTitle, applied.XTitle);
        Assert.Equal(Declared.YTitle, applied.YTitle);
        Assert.Equal(Declared.CanvasWidth, applied.CanvasWidth);
        Assert.Equal(Declared.CanvasHeight, applied.CanvasHeight);
    }

    [Fact]
    public void Apply_Auto_ReturnsDeclaredSpecUnchanged()
    {
        CaseChartSpec applied = CaseChartRange.Auto.Apply(Declared);

        Assert.Same(Declared, applied);
        Assert.True(applied.AutoScaleRange);
    }

    [Theory]
    [InlineData(10d, 10d, -1d, 1d)]     // X 上下限相等 → 零宽轴
    [InlineData(20d, 10d, -1d, 1d)]     // X 上下限填反
    [InlineData(0d, 10d, 5d, 5d)]       // Y 上下限相等
    [InlineData(0d, 10d, 5d, -5d)]      // Y 上下限填反
    [InlineData(double.NaN, 10d, -1d, 1d)] // 非法数值
    public void IsUsable_FalseForDegenerateRectangle(double xMin, double xMax, double yMin, double yMax)
    {
        Assert.False(new CaseChartRange(CaseChartRangeMode.Fixed, xMin, xMax, yMin, yMax).IsUsable);
    }

    [Fact]
    public void Apply_UnusableFixed_DoesNotTouchDeclaredSpec()
    {
        // 范围填错时宁可退回模块声明（自动缩放），也不产出零宽轴的坏图
        CaseChartSpec applied = new CaseChartRange(CaseChartRangeMode.Fixed, 10d, 10d, -1d, 1d).Apply(Declared);

        Assert.Same(Declared, applied);
    }
}
