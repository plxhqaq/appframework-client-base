// ============================================================================
//  文件：UploadPayloadRoundingTests.cs
//  说明：档案「浮点数精度」在上传载荷上的护栏。
//
//  为什么值得测：本地落库/落盘走的是 SavedValueRounding 产出的取整副本，上传载荷则
//  直接取自 GraphExecutionResult（原始精度）——不在装配器里同口径取整，同一批数据会在
//  本地与下游 MES/IoT 出现尾差。这里锁两件事：
//    ① 传入小数位时，主载荷与各通道视图的测试项数值都被收敛（字符串项/空值不动）；
//    ② 未传小数位（开关关闭）时数值保持原始精度，改造前行为不变。
// ============================================================================

using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Upload;

namespace AppFramework.Client.Tests.Upload;

/// <summary>上传载荷的浮点精度收敛（与本地保存同口径）。</summary>
public sealed class UploadPayloadRoundingTests
{
    private readonly ResultUploadPayloadAssembler _assembler = new();

    [Fact]
    public void Assemble_WithDecimalPlaces_RoundsItemsInPayloadAndChannelViews()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan(
                UploadChannelIds.Mes,
                Items: [new UploadItemProjection("Item1", Value: 3.14159265, StringValue: null, IsOk: true, IsJudged: true, Level: null)],
                ExtraItems: [new UploadItemProjection("Extra", Value: 2.718281828, StringValue: null, IsOk: true, IsJudged: false, Level: null,
                    MinValue: 0.111114, MaxValue: 9.876549, StandardValue: 5.555554, ElapsedMs: 77.777774)]),
        ]);

        TestResultUploadPayload payload = Assemble(5, plan);

        // 主载荷（全量）按 5 位收敛，字符串项与未判定值原样
        Assert.Equal(1.23457, payload.Items[0].Value!.Value, 10);
        Assert.Equal("Torque", payload.Items[1].StringValue);
        Assert.Null(payload.Items[1].Value);
        // 未判定项本就无判定值，取整不凭空造值
        Assert.Null(payload.Items[2].Value);
        // 上下限/耗时同样按档案精度收敛
        Assert.Equal(0.12346, payload.Items[0].MinValue!.Value, 10);
        Assert.Equal(2.34568, payload.Items[0].MaxValue!.Value, 10);
        Assert.Equal(123.45679, payload.Items[0].ElapsedMs!.Value, 10);

        // 通道视图里的筛选项与补充项同样收敛
        TestResultUploadPayload view = payload.ForChannel(UploadChannelIds.Mes);
        Assert.Equal(3.14159, view.Items[0].Value!.Value, 10);
        Assert.Equal(2.71828, view.Items[1].Value!.Value, 10);
        Assert.Equal(0.11111, view.Items[1].MinValue!.Value, 10);
        Assert.Equal(9.87655, view.Items[1].MaxValue!.Value, 10);
        Assert.Equal(5.55555, view.Items[1].StandardValue!.Value, 10);
        Assert.Equal(77.77777, view.Items[1].ElapsedMs!.Value, 10);
        // 未编排通道回退全量，仍是收敛后的值
        Assert.Equal(1.23457, payload.ForChannel(UploadChannelIds.IoT).Items[0].Value!.Value, 10);
    }

    [Fact]
    public void Assemble_WithoutDecimalPlaces_KeepsRawValues()
    {
        TestResultUploadPayload payload = Assemble(decimalPlaces: null, plan: null);

        Assert.Equal(1.23456789, payload.Items[0].Value!.Value, 12);
    }

    // ===== 辅助 =====

    private TestResultUploadPayload Assemble(int? decimalPlaces, UploadPlan? plan)
    {
        TestResultUploadPayload? payload = _assembler.Assemble(Context(decimalPlaces), plan);
        Assert.NotNull(payload);
        return payload;
    }

    /// <summary>三个测试项（数值 / 字符串 / 未判定无数值）的最小持久化上下文。</summary>
    private static TestResultPersistenceContext Context(int? decimalPlaces) => new()
    {
        StationNumber = 1,
        StationName = "工位1",
        SerialNumber = "SN001",
        ArchiveName = "A1",
        StartedAt = DateTime.Now.AddSeconds(-3),
        FinishedAt = DateTime.Now,
        ModuleId = "TorqueTest",
        OperatorName = "op",
        SavedValueDecimalPlaces = decimalPlaces,
        ExecutionResult = new GraphExecutionResult
        {
            IsEmptyCurve = false,
            OverallOk = true,
            ItemResults =
            [
                new TestItemResult { ItemName = "Item1", SortNumber = 1, Value = 1.23456789, MinValue = 0.123456789, MaxValue = 2.3456789, ElapsedMs = 123.456789, IsOk = true, IsJudged = true, IsSuccess = true },
                new TestItemResult { ItemName = "Item2", SortNumber = 2, StringValue = "Torque", IsOk = true, IsJudged = true, IsSuccess = true },
                new TestItemResult { ItemName = "Item3", SortNumber = 3, IsOk = true, IsJudged = false, IsSuccess = true },
            ],
        },
    };
}
