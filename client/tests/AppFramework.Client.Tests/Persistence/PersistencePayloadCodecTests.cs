using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;
using Newtonsoft.Json;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// <see cref="PersistencePayloadCodec"/>（H7-B：Newtonsoft→System.Text.Json 版本迁移，现 V1/V2 均用 STJ 读，纯函数）回归护栏。
///
/// 为什么值得测：载荷是历史查询预览/Zip 导出的唯一数据来源，落磁盘/库存 <c>PayloadJson</c>，跨版本读、不可重来。
/// STJ 对 get-only 属性的 <c>CurveData</c>（带参构造、无默认构造）、<c>readonly record struct</c>
/// <c>CurvePoint</c>、以及按名存储的枚举判别器（<c>DataKind</c>/<c>OutputAxis</c>）
/// 的处理差异肉眼不可见——尤其版本 <c>1</c>（历史 Newtonsoft 落盘）现改由 STJ 读回，需锁定能跨读真实 V1 字节。
/// 此处锁定各版本分支的往返保真与结构等价（G1 精神：改动前后各留复现测试）。
///
/// 无硬件 / 无数据库 / 无 UI，全部在内存对象与字符串上进行。
/// </summary>
public sealed class PersistencePayloadCodecTests
{
    private static PersistencePayload MakePayload() => new()
    {
        Version = 1,
        SavedAt = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local),
        OverallOk = true,
        OverallLevel = "A",
        ItemResults =
        [
            new TestItemResult
            {
                ItemName = "扭矩", IsSuccess = true, Value = 9.9, IsOk = true, Level = "OK",
                Marker = new CurvePoint(1, 2, 3), OutputAxis = OutputAxis.XAndY, IsJudged = true, SortNumber = 1, NodeId = "n1",
            },
        ],
        Entries =
        [
            new PersistenceEntry { SourceName = "曲线", Kind = DataKind.Curve, Curve = new CurveData([1, 2, 3], [4, 5, 6]), ExportToXlsx = true },
            new PersistenceEntry { SourceName = "数值", Kind = DataKind.Value, Value = 2.5 },
            new PersistenceEntry { SourceName = "点集", Kind = DataKind.Points, Points = [new CurvePoint(7, 8, 9), new CurvePoint(10, 11, 12)] },
            new PersistenceEntry { SourceName = "文本", Kind = DataKind.String, StringValue = "hello" },
        ],
    };

    [Fact]
    public void Serialize_WritesCurrentVersion_AndMutatesPayload()
    {
        PersistencePayload payload = MakePayload();

        (string json, int version) = PersistencePayloadCodec.Serialize(payload);

        Assert.Equal(PersistencePayloadCodec.CurrentVersion, version);
        Assert.Equal(2, version);
        Assert.Equal(2, payload.Version);
        // 枚举按字符串写（与 V1 磁盘格式一致），而非 STJ 默认的 int
        Assert.Contains("\"Kind\":\"Curve\"", json);
        Assert.Contains("\"OutputAxis\":\"XAndY\"", json);
        Assert.Contains("\"Version\":2", json);
    }

    [Fact]
    public void Roundtrip_V2_PreservesAllFields()
    {
        PersistencePayload payload = MakePayload();
        (string json, int version) = PersistencePayloadCodec.Serialize(payload);

        PersistencePayload? rt = PersistencePayloadCodec.Deserialize(json, version);

        Assert.NotNull(rt);
        Assert.Equal(2, rt.Version);
        Assert.True(rt.OverallOk);
        Assert.Equal("A", rt.OverallLevel);
        Assert.Equal(payload.SavedAt.Year, rt.SavedAt.Year);
        Assert.Equal(payload.SavedAt.Second, rt.SavedAt.Second);

        // 测试项：枚举判别器 + record struct 标记点
        TestItemResult item = Assert.Single(rt.ItemResults);
        Assert.Equal("扭矩", item.ItemName);
        Assert.Equal(OutputAxis.XAndY, item.OutputAxis);
        Assert.Equal(9.9, item.Value);
        Assert.NotNull(item.Marker);
        Assert.Equal(1, item.Marker!.Value.X);
        Assert.Equal(3, item.Marker!.Value.Time);

        // 条目：四种 Kind 分支
        Assert.Equal(4, rt.Entries.Count);
        PersistenceEntry curve = rt.Entries[0];
        Assert.Equal(DataKind.Curve, curve.Kind);
        Assert.Equal([1, 2, 3], curve.Curve!.X);
        Assert.Equal([4, 5, 6], curve.Curve!.Y);
        Assert.True(curve.ExportToXlsx);
        Assert.Equal(DataKind.Value, rt.Entries[1].Kind);
        Assert.Equal(2.5, rt.Entries[1].Value);
        Assert.Equal(DataKind.Points, rt.Entries[2].Kind);
        Assert.Equal(2, rt.Entries[2].Points!.Count);
        Assert.Equal(12, rt.Entries[2].Points![1].Time);
        Assert.Equal(DataKind.String, rt.Entries[3].Kind);
        Assert.Equal("hello", rt.Entries[3].StringValue);
    }

    [Fact]
    public void Deserialize_V1NewtonsoftJson_ViaVersion1Branch()
    {
        // 用 Newtonsoft 产出一段 Version=1 的旧格式 JSON（模拟既有历史记录），再走 version=1 分支读回
        string v1Json = JsonConvert.SerializeObject(MakePayload());

        PersistencePayload? rt = PersistencePayloadCodec.Deserialize(v1Json, 1);

        Assert.NotNull(rt);
        Assert.Equal(1, rt.Version);
        Assert.Equal(DataKind.Curve, rt.Entries[0].Kind);
        Assert.Equal([1, 2, 3], rt.Entries[0].Curve!.X);
        Assert.Equal(OutputAxis.XAndY, rt.ItemResults[0].OutputAxis);
    }

    [Fact]
    public void Deserialize_HandCraftedV1Literal_LocksOnDiskContract()
    {
        // 手工锁定磁盘契约：PascalCase + 字符串枚举 + 整值 double 带 .0（Newtonsoft V1 的真实形态）
        const string v1Json = """
            {"Version":1,"SavedAt":"2026-03-04T05:06:07","OverallOk":true,"OverallLevel":"A",
             "ItemResults":[{"ItemName":"it","IsSuccess":false,"Value":9.9,"IsOk":false,"Level":"OK",
               "Marker":{"X":1.0,"Y":2.0,"Time":3.0},"OutputAxis":"XAndY","IsJudged":true,"SortNumber":0,"NodeId":"","IsHidden":false}],
             "Entries":[{"SourceName":"s","Kind":"Curve","Curve":{"X":[1.0,2.0,3.0],"Y":[4.0,5.0,6.0],"Count":3,"IsEmpty":false},
               "ExportToXlsx":true,"Points":null,"Value":null,"StringValue":null,"TestItem":null}]}
            """;

        PersistencePayload? rt = PersistencePayloadCodec.Deserialize(v1Json, 1);

        Assert.NotNull(rt);
        Assert.Equal(1, rt.Version);
        Assert.Equal(DataKind.Curve, rt.Entries[0].Kind);
        Assert.Equal([1, 2, 3], rt.Entries[0].Curve!.X);
        Assert.Equal(3, rt.Entries[0].Curve!.Count); // get-only 计算属性由构造回填，读时忽略磁盘 "Count"/"IsEmpty"
        Assert.Equal(OutputAxis.XAndY, rt.ItemResults[0].OutputAxis);
    }

    [Fact]
    public void V2Output_IsStructurallyReadableByV1Branch()
    {
        // 结构等价护栏：V2（STJ+字符串枚举）产出可被 V1（Newtonsoft）分支正确解码——
        // 这是「将来若要 eager 迁移 V1→V2」的信心来源；当前运行期不做跨分支读（V1 记录仍走 version=1）。
        (string v2Json, int _) = PersistencePayloadCodec.Serialize(MakePayload());

        PersistencePayload? viaV1 = PersistencePayloadCodec.Deserialize(v2Json, 1);

        Assert.NotNull(viaV1);
        Assert.Equal(DataKind.Curve, viaV1.Entries[0].Kind);
        Assert.Equal([1, 2, 3], viaV1.Entries[0].Curve!.X);
        Assert.Equal(OutputAxis.XAndY, viaV1.ItemResults[0].OutputAxis);
    }

    [Fact]
    public void Deserialize_UnknownVersion_Throws()
    {
        string json = PersistencePayloadCodec.Serialize(MakePayload()).Json;

        Assert.Throws<InvalidDataException>(() => PersistencePayloadCodec.Deserialize(json, 99));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Deserialize_BlankJson_ReturnsNull(string json)
    {
        Assert.Null(PersistencePayloadCodec.Deserialize(json, 2));
    }
}
