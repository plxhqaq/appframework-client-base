using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 图定义校验器的连线规则内核 <see cref="GraphValidator"/>（public static，纯函数）。
///
/// 为什么值得测：<see cref="GraphValidator.IsConnectionAllowed"/> 是「编辑器实时连线」与
/// 「引擎执行前强制校验」共用的单一事实源——分区连线矩阵一旦漏项/多项，会让非法图被执行或
/// 合法图被拒，且这类表驱动逻辑回归肉眼极难发现。此处锁定矩阵的关键放行/拦截单元与
/// 数据类型可读描述（与 <c>Validate</c> 共用），不涉及需要资源解析的 <c>Validate</c> 本体。
/// </summary>
public sealed class GraphConnectionRulesTests
{
    [Theory]
    // 放行：分区内的合法相邻
    [InlineData(NodeKind.Source, NodeKind.InputAdapter, true)]
    [InlineData(NodeKind.InputAdapter, NodeKind.InputAdapter, true)]
    [InlineData(NodeKind.Source, NodeKind.Algorithm, true)]
    [InlineData(NodeKind.InputAdapter, NodeKind.Algorithm, true)]
    [InlineData(NodeKind.Algorithm, NodeKind.Algorithm, true)]
    [InlineData(NodeKind.Algorithm, NodeKind.Output, true)]           // 输出接算法
    [InlineData(NodeKind.Source, NodeKind.Output, true)]              // 标量数据源可直连输出（曲线源由类型校验拦截）
    [InlineData(NodeKind.Correction, NodeKind.Output, true)]
    [InlineData(NodeKind.Correction, NodeKind.Algorithm, true)]
    [InlineData(NodeKind.PostOutput, NodeKind.Output, true)]
    [InlineData(NodeKind.PostOutput, NodeKind.Persistence, true)]
    [InlineData(NodeKind.Output, NodeKind.Persistence, true)]         // 持久化为终点
    // 拦截：反向 / 越级 / 终点出边
    [InlineData(NodeKind.Output, NodeKind.Algorithm, false)]          // 输出不能回流算法
    [InlineData(NodeKind.Persistence, NodeKind.Algorithm, false)]     // 持久化是终点，无出边
    [InlineData(NodeKind.Algorithm, NodeKind.InputAdapter, false)]    // 适配器只在算法之前
    [InlineData(NodeKind.Source, NodeKind.Source, false)]
    [InlineData(NodeKind.Output, NodeKind.Output, false)]
    public void IsConnectionAllowed_MatchesPartitionMatrix(NodeKind from, NodeKind to, bool expected)
    {
        Assert.Equal(expected, GraphValidator.IsConnectionAllowed(from, to));
    }

    [Fact]
    public void OutputAllowedInputKinds_IsValuePointsString()
    {
        // 后处理输出节点固定约束：只收 值 / 点 / 字符串（曲线须经算法处理，不能直连）
        DataKind[] expected = [DataKind.Value, DataKind.Points, DataKind.String];
        Assert.Equal(expected, GraphValidator.OutputAllowedInputKinds);
        Assert.Equal(1, GraphValidator.OutputMaxInputCount);
    }

    [Theory]
    [InlineData(DataKind.Value, "值")]
    [InlineData(DataKind.Curve, "曲线")]
    [InlineData(DataKind.Points, "点")]
    [InlineData(DataKind.String, "字符串")]
    [InlineData(DataKind.Dynamic, "动态")]
    [InlineData(DataKind.TestItem, "测试项结果")]
    [InlineData(DataKind.None, "未配置")]
    public void DescribeDataKind_ReturnsLocalizedChineseLabel(DataKind kind, string expected)
    {
        Assert.Equal(expected, GraphValidator.DescribeDataKind(kind));
    }
}
