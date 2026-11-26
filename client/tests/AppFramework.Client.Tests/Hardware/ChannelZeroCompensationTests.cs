using AppFramework.Hardware.DataAcquisition.Services;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// 设备调试「自动清零」的补偿值计算 <see cref="ChannelZeroService"/>（internal static 纯函数）。
///
/// 为什么值得测：软件清零的换算式是「显示值 = 原始值 × 系数 + 清零值」，要让读数归零，
/// 写回的必须是「旧清零值 - 当前显示值」这个**相反符号**。若哪天有人把它改成
/// 「直接用读到的显示值」，按钮看起来仍在动、日志照写、配置照落，读数却会朝反方向翻倍——
/// 属于典型「静默失效」，只有把符号锁进用例才拦得住。系数无关性也在此锁定
/// （回退分支与自动清零共用同一公式，两条入口必须同结果）。
/// </summary>
public sealed class ChannelZeroCompensationTests
{
    [Theory]
    [InlineData(0.0, 5.0, -5.0)]        // 无历史清零值：取显示值的负数
    [InlineData(0.0, -3.0, 3.0)]        // 负读数同样归零
    [InlineData(0.0, 0.0, 0.0)]         // 已在零位：保持 0，不产生漂移
    [InlineData(2.0, 7.0, -5.0)]        // 有历史清零值：按差值补偿，而非覆盖成 -7
    [InlineData(-1.5, 2.25, -3.75)]     // 小数与负旧值
    public void ComputeAutoZeroValue_SubtractsDisplayFromCurrentZero(double currentZero, double displayValue, double expected)
        => Assert.Equal(expected, ChannelZeroService.ComputeAutoZeroValue(currentZero, displayValue), 10);

    [Theory]
    [InlineData(1.0, 12.0, 0.0)]        // 系数 1、无旧清零值
    [InlineData(0.37, -8.5, 3.0)]       // 非 1 系数 + 负原始值 + 非零旧清零值
    [InlineData(100.0, 0.25, -1.7)]     // 大系数（力传感器常见）
    public void CompensatedReading_FallsBackToZero_RegardlessOfScale(double scale, double rawValue, double currentZero)
    {
        double scaledValue = rawValue * scale;
        // 当前显示值已含旧清零值
        double displayValue = scaledValue + currentZero;

        double newZero = ChannelZeroService.ComputeAutoZeroValue(currentZero, displayValue);

        // 换算式重放：原始值 × 系数 + 新清零值 ⇒ 必须归零
        Assert.Equal(0.0, scaledValue + newZero, 10);
    }

    [Fact]
    public void WritingRawDisplayValue_LeavesReadingDoubled_SignIsNegatedOnPurpose()
    {
        // 反向护栏：把「读到的显示值」直接当清零值写回是错误口径，读数不会归零而是翻倍
        const double rawScaledValue = 4.0;
        const double currentZero = 1.0;
        double displayValue = rawScaledValue + currentZero;

        double wrong = displayValue;
        double right = ChannelZeroService.ComputeAutoZeroValue(currentZero, displayValue);

        Assert.NotEqual(0.0, rawScaledValue + wrong, 10);
        Assert.Equal(0.0, rawScaledValue + right, 10);
    }
}
