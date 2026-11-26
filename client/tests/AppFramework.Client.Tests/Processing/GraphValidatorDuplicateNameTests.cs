using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 节点名作用域「同类型内唯一」的校验侧护栏。
///
/// 现场问题：老档案里一个测试项叫「X」，导入后拆成计算项 + 输出项两步，
/// 若按全图查重，输出项会被判重名（转换器也会给它加序号），可两者本就不是同一类节点。
/// 规则：输出项之间不能重名（测试项名是写盘与界面上的身份），其余类型彼此不约束。
/// </summary>
public sealed class GraphValidatorDuplicateNameTests
{
    [Fact]
    public void SameNameAcrossDifferentKinds_IsValid()
    {
        // 计算项与输出项同名（老档案导入后的常见形态）：不判重名、不阻断执行
        ProcessingGraphDefinition graph = BuildGraph(algorithmNames: ["同名"], outputNames: ["同名"]);

        Assert.Empty(GraphValidator.Validate(graph));
    }

    [Fact]
    public void DuplicateOutputNames_AreStillRejected()
    {
        // 同类型（输出项）之间照旧不能重名
        ProcessingGraphDefinition graph = BuildGraph(algorithmNames: ["甲", "乙"], outputNames: ["同名", "同名"]);

        string expected = string.Format(
            CultureInfo.CurrentCulture, LanguageManager.Instance["EXC_DuplicateTestItemName"], "同名");

        Assert.Contains(expected, GraphValidator.Validate(graph));
    }

    /// <summary>
    /// 源（Go）→ 若干计算项（各自接源）→ 若干输出项（第 i 个输出接第 i 个计算项）。
    /// 只走不带工具解析器的 <see cref="GraphValidator.Validate(ProcessingGraphDefinition?)"/>：
    /// 本测试关心的是命名规则，输入类型约束不在范围内。
    /// </summary>
    private static ProcessingGraphDefinition BuildGraph(
        IReadOnlyList<string> algorithmNames, IReadOnlyList<string> outputNames)
    {
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode
        {
            Id = "src",
            Kind = NodeKind.Source,
            Name = "Go",
            InputKey = "Go"
        });

        for (int i = 0; i < algorithmNames.Count; i++)
        {
            graph.Nodes.Add(new GraphNode
            {
                Id = $"calc{i}",
                Kind = NodeKind.Algorithm,
                Name = algorithmNames[i],
                ToolId = "Math.Expression",
                InputIds = ["src"]
            });
        }

        for (int i = 0; i < outputNames.Count; i++)
        {
            // 输出项固定单上游：计算项多于输出项时按顺序复用
            // System.Math 需写全名：测试工程里有 AppFramework.Client.Tests.Math 命名空间，裸 Math 会被它遮住
            string upstreamId = algorithmNames.Count == 0 ? "src" : $"calc{System.Math.Min(i, algorithmNames.Count - 1)}";
            graph.Nodes.Add(new GraphNode
            {
                Id = $"out{i}",
                Kind = NodeKind.Output,
                Name = outputNames[i],
                InputIds = [upstreamId]
            });
        }

        return graph;
    }
}
