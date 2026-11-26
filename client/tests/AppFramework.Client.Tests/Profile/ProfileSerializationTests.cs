using System.Text.Json;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Profile.Models;
using AppFramework.Service.Profile.Serialization;

namespace AppFramework.Client.Tests.Profile;

/// <summary>
/// 档案 / 数据链图 JSON 迁移到 System.Text.Json（H7-B2）的往返与降级行为护栏。
///
/// 为什么值得测：切换序列化器不会有编译错误，失败全是运行期静默退化，且只在保存/读回时暴露：
/// 1) <see cref="IModuleProfileSection"/> 多态若仍走 Newtonsoft 特性、而读侧改用 STJ，会直接读不回具体段类型；
/// 2) <c>GraphNode.Parameters</c> 的 <c>object?</c> 值若没被拉平，会读回 <see cref="JsonElement"/>，
///    使引擎的 <c>value is double</c> / <c>Convert.ToXxx</c> 全部退化；
/// 3) 枚举若丢了字符串判别器，会以整数落盘，与既有档案语义（按名存储）漂移；
/// 4) 未注册模块的档案段必须降级为 null，绝不让整档案反序列化抛异常。
///
/// 无硬件 / 无 UI / 无数据库，全部在内存对象与字符串上进行（G1-7：改动配复现测试）。
/// </summary>
public sealed class ProfileSerializationTests
{
    private const string SampleModuleId = "sample-module-for-tests";

    public ProfileSerializationTests()
    {
        // 登记一个测试专用档案段类型；registry 为进程级静态，重复登记幂等。
        ModuleProfileSectionRegistry.Register(SampleModuleId, typeof(SampleSection));
    }

    private static TestProfile MakeProfile(IModuleProfileSection? section) => new()
    {
        ProfileName = "p1",
        ModuleId = section?.ModuleId ?? string.Empty,
        ModuleSection = section,
        Description = "desc",
        CodeRule = "^SN",
        CodeRuleRegularExpressionEnable = true,
    };

    // ===== ① 模块段多态往返：按 ModuleId 判別，不落 CLR 类型名 =====

    [Fact]
    public void ModuleSection_RoundTrips_ByModuleId_WithoutClrType()
    {
        TestProfile profile = MakeProfile(new SampleSection
        {
            ModuleId = SampleModuleId,
            TorqueTarget = 12.5,
            Note = "hi",
        });

        string json = ProfileJson.Serialize(profile);

        Assert.DoesNotContain("$type", json, StringComparison.Ordinal);
        Assert.DoesNotContain(typeof(SampleSection).FullName!, json, StringComparison.Ordinal);

        TestProfile? back = ProfileJson.Deserialize<TestProfile>(json);

        Assert.NotNull(back);
        SampleSection? section = Assert.IsType<SampleSection>(back!.ModuleSection);
        Assert.Equal(SampleModuleId, section.ModuleId);
        Assert.Equal(12.5, section.TorqueTarget);
        Assert.Equal("hi", section.Note);
    }

    [Fact]
    public void ModuleSection_Null_IsOmittedAndReadsAsNull()
    {
        TestProfile profile = MakeProfile(null);
        string json = ProfileJson.Serialize(profile);

        // DefaultIgnoreCondition=WhenWritingNull：null 段整键省略
        Assert.DoesNotContain("moduleSection", json, StringComparison.OrdinalIgnoreCase);

        TestProfile? back = ProfileJson.Deserialize<TestProfile>(json);
        Assert.Null(back!.ModuleSection);
    }

    [Fact]
    public void ModuleSection_UnregisteredModule_DegradesToNull()
    {
        // 段对象带一个未登记的 ModuleId：读侧 registry.Resolve 返回 null，整档案仍成功读回
        TestProfile profile = MakeProfile(new SampleSection
        {
            ModuleId = "module-not-registered-xyz",
            TorqueTarget = 1,
            Note = "x",
        });

        string json = ProfileJson.Serialize(profile);
        TestProfile? back = ProfileJson.Deserialize<TestProfile>(json);

        Assert.NotNull(back);
        Assert.Null(back!.ModuleSection);
        // 其余字段不受影响
        Assert.Equal("p1", back.ProfileName);
    }

    // ===== ② GraphNode.Parameters：object 值拉平成 CLR 基元，非 JsonElement =====

    [Fact]
    public void GraphNodeParameters_RoundTrip_AsClrPrimitives()
    {
        TestProfile profile = MakeProfile(null);
        profile.DataGraph = new ProcessingGraphDefinition();
        GraphNode node = new()
        {
            Id = "n1",
            Kind = NodeKind.Algorithm,
            Name = "calc",
            ToolId = "tool.add",
        };
        node.Parameters["count"] = 7L;
        node.Parameters["ratio"] = 1.25d;
        node.Parameters["label"] = "abc";
        node.Parameters["flag"] = true;
        node.Parameters["nested"] = new Dictionary<string, object?> { ["k"] = 3L };
        node.Parameters["list"] = new List<object?> { 1L, 2L, 3L };
        profile.DataGraph.Nodes.Add(node);

        string json = ProfileJson.Serialize(profile);
        TestProfile? back = ProfileJson.Deserialize<TestProfile>(json);

        Assert.NotNull(back);
        GraphNode bn = back!.DataGraph.Nodes.Single();
        Assert.Equal(NodeKind.Algorithm, bn.Kind);

        Assert.IsType<long>(bn.Parameters["count"]);
        Assert.IsType<double>(bn.Parameters["ratio"]);
        Assert.IsType<string>(bn.Parameters["label"]);
        Assert.IsType<bool>(bn.Parameters["flag"]);
        Assert.IsNotType<JsonElement>(bn.Parameters["count"]);

        Dictionary<string, object?>? nested = Assert.IsType<Dictionary<string, object?>>(bn.Parameters["nested"]);
        Assert.IsType<long>(nested!["k"]);
        List<object?>? list = Assert.IsType<List<object?>>(bn.Parameters["list"]);
        Assert.Equal(3, list!.Count);
        Assert.IsType<long>(list[0]);
    }

    [Fact]
    public void DataGraph_DefaultsReplacedByJson_NotAppended()
    {
        // 默认图含 3 个 Source 节点；带 1 个节点的 JSON 反序列化后应恰为该 1 个，不与默认叠加
        TestProfile profile = MakeProfile(null);
        profile.DataGraph = new ProcessingGraphDefinition();
        profile.DataGraph.Nodes.Add(new GraphNode { Id = "only", Kind = NodeKind.Output, Name = "out" });

        string json = ProfileJson.Serialize(profile);
        TestProfile? back = ProfileJson.Deserialize<TestProfile>(json);

        GraphNode bn = Assert.Single(back!.DataGraph.Nodes);
        Assert.Equal("only", bn.Id);
        Assert.Equal(NodeKind.Output, bn.Kind);
    }

    // ===== ③ 枚举以字符串落盘；读回对大小写不敏感（兼容历史/手改） =====

    [Fact]
    public void Enums_Serialize_AsMemberNames()
    {
        TestProfile profile = MakeProfile(null);
        profile.DataGraph.OverallJudgeLogic = OverallJudgeLogic.Or;
        profile.DataGraph.Nodes.Add(new GraphNode { Id = "s", Kind = NodeKind.Source, Name = "Go", JudgeAxis = JudgeAxis.X });

        string json = ProfileJson.Serialize(profile);

        // WriteIndented=true → 冒号后有空格；断言枚举以成员名（字符串）而非整数落盘
        Assert.Contains("\"kind\": \"Source\"", json, StringComparison.Ordinal);
        Assert.Contains("\"judgeAxis\": \"X\"", json, StringComparison.Ordinal);
        Assert.Contains("\"overallJudgeLogic\": \"Or\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_LegacyPascalCaseEnumString_LikeCamelCase()
    {
        // 迁移前 Newtonsoft 落盘为 PascalCase 键 + 枚举成员名；PropertyNameCaseInsensitive 让新读侧照样吃下
        const string legacy = """
        {"ProfileName":"p9","ModuleId":"","Description":"","Version":3,
         "DataGraph":{"Version":1,"OverallJudgeLogic":"And",
           "Nodes":[{"Id":"n1","Kind":"Algorithm","Name":"calc","Parameters":{"ratio":2.5,"flag":true}}]}}
        """;

        TestProfile? back = ProfileJson.Deserialize<TestProfile>(legacy);

        Assert.NotNull(back);
        Assert.Equal("p9", back!.ProfileName);
        Assert.Equal(3, back.Version);
        Assert.Equal(OverallJudgeLogic.And, back.DataGraph.OverallJudgeLogic);
        GraphNode n = Assert.Single(back.DataGraph.Nodes);
        Assert.Equal(NodeKind.Algorithm, n.Kind);
        Assert.IsType<double>(n.Parameters["ratio"]);
        Assert.IsType<bool>(n.Parameters["flag"]);
    }

    /// <summary>测试专用模块档案段（模拟各测试模块注册的私有段类型）。</summary>
    public sealed class SampleSection : IModuleProfileSection
    {
        public string ModuleId { get; set; } = string.Empty;
        public double TorqueTarget { get; set; }
        public string Note { get; set; } = string.Empty;
    }
}
