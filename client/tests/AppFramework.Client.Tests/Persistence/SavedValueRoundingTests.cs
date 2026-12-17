using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Profile.Models;
using AppFramework.Service.Profile.Serialization;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// <see cref="SavedValueRounding"/> 与档案「保存浮点精度」设置字段的回归护栏。
///
/// 为什么值得测：该开关一旦打开，落库载荷 JSON 与落盘 CSV/Xlsx 全部改由取整后的副本生成，
/// 而载荷条目与 <see cref="GraphExecutionResult"/> 共享同一批对象——就地取整会连带改动
/// 工位界面显示与上传数据（本设置只约束「保存」），因此必须锁定「只产出副本、不动源对象」。
/// 另外旧档案 JSON 缺这两个字段时必须回落到「开启 + 5 位」（与新建档案同一默认），
/// 避免升级后同一份档案在不同机器上保存精度不一致。
///
/// 无硬件 / 无数据库 / 无 UI，全部在内存对象与字符串上进行。
/// </summary>
public sealed class SavedValueRoundingTests
{
    private static PersistencePayload MakePayload() => new()
    {
        SavedAt = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local),
        OverallOk = true,
        OverallLevel = "A",
        ModuleId = "TorqueTest",
        OperatorName = "op",
        ItemResults =
        [
            new TestItemResult
            {
                ItemName = "±5N.mm",
                IsSuccess = true,
                Value = 1.23456789,
                IsOk = true,
                XValue = 2.345678901,
                YValue = 3.4567891,
                Marker = new CurvePoint(4.56789123, 5.6789123, 6.7891234),
                OutputAxis = OutputAxis.XAndY,
                IsJudged = true,
                SortNumber = 1,
                NodeId = "n1",
                ShouldPersist = true,
            },
        ],
        Entries =
        [
            new PersistenceEntry
            {
                SourceName = "曲线",
                Kind = DataKind.Curve,
                ExportToXlsx = true,
                Curve = new CurveData([0.12345678, 1.11111111], [9.87654321, 2.22222222]),
            },
            new PersistenceEntry { SourceName = "数值", Kind = DataKind.Value, Value = 7.65432109 },
            new PersistenceEntry
            {
                SourceName = "点集",
                Kind = DataKind.Points,
                Points = [new CurvePoint(8.87654321, 9.98765432, 0.12345678)],
            },
            new PersistenceEntry { SourceName = "文本", Kind = DataKind.String, StringValue = "abc" },
        ],
    };

    [Fact]
    public void Apply_RoundsEveryFloat()
    {
        PersistencePayload rounded = SavedValueRounding.Apply(MakePayload(), 5);

        TestItemResult item = Assert.Single(rounded.ItemResults);
        Assert.Equal(1.23457, item.Value!.Value, 10);
        Assert.Equal(2.34568, item.XValue!.Value, 10);
        Assert.Equal(3.45679, item.YValue!.Value, 10);
        Assert.Equal(new CurvePoint(4.56789, 5.67891, 6.78912), item.Marker!.Value);
        // 判定结果与非数值字段原样搬运
        Assert.True(item.IsOk);
        Assert.True(item.IsJudged);
        Assert.True(item.ShouldPersist);
        Assert.Equal("±5N.mm", item.ItemName);

        PersistenceEntry curve = rounded.Entries[0];
        Assert.Equal(0.12346, curve.Curve!.X[0], 10);
        Assert.Equal(9.87654, curve.Curve.Y[0], 10);
        Assert.True(curve.ExportToXlsx);

        Assert.Equal(7.65432, rounded.Entries[1].Value!.Value, 10);
        Assert.Equal(new CurvePoint(8.87654, 9.98765, 0.12346), Assert.Single(rounded.Entries[2].Points!));
        Assert.Equal("abc", rounded.Entries[3].StringValue);
    }

    [Fact]
    public void Apply_DoesNotTouchSourcePayload()
    {
        PersistencePayload source = MakePayload();
        double[] sourceX = source.Entries[0].Curve!.X;

        _ = SavedValueRounding.Apply(source, 5);

        // 源对象（= 数据链执行结果同一批实例）必须保持原始精度
        Assert.Equal(1.23456789, source.ItemResults[0].Value!.Value, 12);
        Assert.Equal(0.12345678, sourceX[0], 12);
        Assert.Equal(7.65432109, source.Entries[1].Value!.Value, 12);
        Assert.Same(sourceX, source.Entries[0].Curve!.X);
    }

    [Fact]
    public void Apply_ClampsDecimalPlaces()
    {
        // 负数按 0 位（取整到整数）处理，超大位数按上限 20 处理，均不抛异常
        Assert.Equal(1d, SavedValueRounding.Apply(MakePayload(), -3).ItemResults[0].Value!.Value);
        double high = SavedValueRounding.Apply(MakePayload(), 99).ItemResults[0].Value!.Value;
        Assert.Equal(1.23456789, high, 12);
        Assert.Equal(20, SavedValueRounding.MaxDecimalPlaces);
    }

    [Fact]
    public void Round_SupportsTwentyDecimalPlaces_ForTinyCapacitanceValues()
    {
        // pF 级小值（如 0.70000 pF）在 20 位精度下不能因 Math.Round 上限 15 抛异常
        Assert.Equal(0.7, SavedValueRounding.Round(0.7, 20));
        Assert.Equal(1e-18, SavedValueRounding.Round(1e-18, 20));
        Assert.Equal(0.00000000000000000001, SavedValueRounding.Round(1e-20, 20));

        PersistenceEntry entry = Assert.Single(
            SavedValueRounding.Apply(new PersistencePayload
            {
                Entries = [new PersistenceEntry { SourceName = "pF", Kind = DataKind.Value, Value = 0.7 }],
            }, 20).Entries);
        Assert.Equal(0.7, entry.Value!.Value);
    }

    [Fact]
    public void Apply_KeepsNonFiniteValues()
    {
        PersistencePayload payload = new()
        {
            ItemResults =
            [
                new TestItemResult { ItemName = "NaN", Value = double.NaN },
                new TestItemResult { ItemName = "Inf", Value = double.PositiveInfinity },
            ],
        };

        PersistencePayload rounded = SavedValueRounding.Apply(payload, 5);

        Assert.True(double.IsNaN(rounded.ItemResults[0].Value!.Value));
        Assert.True(double.IsPositiveInfinity(rounded.ItemResults[1].Value!.Value));
    }

    [Fact]
    public void Apply_KeepsCalculatedFlagAndSupplementaryFields()
    {
        // 取整副本是全新实例：漏拷的字段会静默丢失 ——
        // IsCalculatedItem 丢了老结构「计算值」后缀消失，MarkerSourceToolId 丢了图表不标点，
        // Unit/Min/Max/Remark/ElapsedMs 是上传通道字段。这里全部钉住。
        PersistencePayload payload = new()
        {
            ItemResults =
            [
                new TestItemResult
                {
                    ItemName = "H1.2-H1.1",
                    Value = 3.14159265,
                    MarkerSourceToolId = "Curve.InflectionPoint",
                    IsCalculatedItem = true,
                    Unit = "N.mm",
                    MinValue = 1.234567,
                    MaxValue = 9.8765432,
                    Remark = "step",
                    ElapsedMs = 12.3456789,
                },
            ],
        };

        TestItemResult rounded = Assert.Single(SavedValueRounding.Apply(payload, 3).ItemResults);

        Assert.True(rounded.IsCalculatedItem);
        Assert.Equal("Curve.InflectionPoint", rounded.MarkerSourceToolId);
        Assert.Equal("N.mm", rounded.Unit);
        Assert.Equal("step", rounded.Remark);
        Assert.Equal(1.235, rounded.MinValue!.Value, 10);
        Assert.Equal(9.877, rounded.MaxValue!.Value, 10);
        Assert.Equal(12.346, rounded.ElapsedMs!.Value, 10);
        Assert.Equal(3.142, rounded.Value!.Value, 10);
    }

    [Fact]
    public void TestProfile_LegacyJsonWithoutFields_FallsBackToEnabledAndFivePlaces()
    {
        TestProfile profile = ProfileJson.Deserialize<TestProfile>("{\"profileName\":\"旧档案\"}")!;

        Assert.True(profile.SavedValueRoundingEnable);
        Assert.Equal(SavedValueRounding.DefaultDecimalPlaces, profile.SavedValueDecimalPlaces);
        Assert.Equal(SavedValueRounding.DefaultDecimalPlaces, profile.EffectiveSavedValueDecimalPlaces!.Value);
    }

    [Fact]
    public void TestProfile_Roundtrip_KeepsRoundingSettings_AndOmitsComputedProperty()
    {
        TestProfile profile = new()
        {
            ProfileName = "新档案",
            SavedValueRoundingEnable = true,
            SavedValueDecimalPlaces = 3,
        };

        string json = ProfileJson.Serialize(profile);

        Assert.Contains("\"savedValueRoundingEnable\": true", json);
        Assert.Contains("\"savedValueDecimalPlaces\": 3", json);
        // 计算属性只供保存链路读取，不落盘
        Assert.DoesNotContain("effectiveSavedValueDecimalPlaces", json, StringComparison.OrdinalIgnoreCase);

        TestProfile reloaded = ProfileJson.Deserialize<TestProfile>(json)!;
        Assert.True(reloaded.SavedValueRoundingEnable);
        Assert.Equal(3, reloaded.SavedValueDecimalPlaces);
        Assert.Equal(3, reloaded.EffectiveSavedValueDecimalPlaces);
    }
}
