using System.Text.Json;
using AppFramework.Data.Processing.Tools.Expression;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// <see cref="MathExpressionTool.ParseVariableMap"/> / <see cref="MathExpressionTool.ParseVariableAxes"/>
/// 对三种载荷形态（内存 <c>Dictionary</c>、原始 JSON <see cref="JsonElement"/> 对象、<c>null</c>）的解码护栏。
///
/// 为什么值得测（H7-B2 收尾，G1-7）：变量映射的 <c>object?</c> 值在档案经 System.Text.Json 读回后被拉平成
/// <c>Dictionary&lt;string,object?&gt;</c>（引擎/节点推断走这条），但节点参数也可能以原始 <see cref="JsonElement"/>
/// 形态抵达（非档案序列化路径）。迁移前该路径由 Newtonsoft 的 <c>JObject</c> 分支承接，删 Newtonsoft 后改由
/// <c>JsonElement</c> 分支承接——若分支缺失或 null/取文本处理不一致，会静默丢变量映射、表达式求解退化。
/// 此处锁定「同一份键值，Dictionary 与 JsonElement 两条分支结果一致，且都跳过 null」。纯内存、确定性。
/// </summary>
public sealed class MathExpressionToolVariableMapTests
{
    [Fact]
    public void ParseVariableMap_FromDictionary_FlattensToStringValues_AndSkipsNull()
    {
        Dictionary<string, object?> dict = new()
        {
            ["a"] = "curveA",
            ["b"] = 7,
            ["skip"] = null,
        };

        IReadOnlyDictionary<string, string> map = MathExpressionTool.ParseVariableMap(dict);

        Assert.Equal("curveA", map["a"]);
        Assert.Equal("7", map["b"]);
        Assert.False(map.ContainsKey("skip"));
    }

    [Fact]
    public void ParseVariableMap_FromJsonElementObject_MatchesDictionaryBranch()
    {
        const string json = """{"a":"curveA","b":7,"skip":null}""";
        using JsonDocument doc = JsonDocument.Parse(json);

        IReadOnlyDictionary<string, string> fromJson = MathExpressionTool.ParseVariableMap(doc.RootElement);

        Assert.Equal("curveA", fromJson["a"]);
        Assert.Equal("7", fromJson["b"]);
        Assert.False(fromJson.ContainsKey("skip")); // JsonValueKind.Null → 与 Dictionary 分支一样跳过
    }

    [Fact]
    public void ParseVariableMap_NullInput_ReturnsEmpty()
    {
        Assert.Empty(MathExpressionTool.ParseVariableMap(null));
    }

    [Fact]
    public void ParseVariableAxes_NormalizesLegacyArraySuffix_IgnoresInvalid()
    {
        Dictionary<string, object?> dict = new()
        {
            ["x1"] = "X",
            ["x2"] = "XArray",
            ["y1"] = "Y",
            ["y2"] = "YArray",
            ["bad"] = "Z",
        };

        IReadOnlyDictionary<string, string> axes = MathExpressionTool.ParseVariableAxes(dict);

        Assert.Equal("X", axes["x1"]);
        Assert.Equal("X", axes["x2"]);
        Assert.Equal("Y", axes["y1"]);
        Assert.Equal("Y", axes["y2"]);
        Assert.False(axes.ContainsKey("bad"));
    }
}
