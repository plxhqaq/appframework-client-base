// ============================================================================
//  文件：ServoPressDataChainDefaults.cs
//  说明：伺服压机数据链默认定义（逻辑层，UI 描述符与结果评估共用）：
//        · 数据源：PressCurve（实时压装曲线：X=位置mm，Y=压力kg，Time=ms）
//                  MaxPressure（最大压力：结束后稳态峰值压力，kg，标量）
//                  FinalPressure（最后压力：结束后稳态结束压力，kg，标量）
//        · 默认链：MaxPressure 源 → 输出“最大压力”（界面显示/参与判定）→ 数据持久化（Persist.DataSink）。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module;

namespace AppFramework.Module.ServoPress.Models;

public static class ServoPressDataChainDefaults
{
    public const string PressCurveKey = "PressCurve";
    public const string MaxPressureKey = "MaxPressure";
    public const string FinalPressureKey = "FinalPressure";

    public const string DefaultOutputNodeId = "out_max_pressure";
    public const string DefaultOutputNodeName = "最大压力";
    public const string DefaultSourceNodeId = "src_max_pressure";
    public const string DefaultPersistNodeId = "persist_data";
    public const string PersistToolId = "Persist.DataSink";

    public static IReadOnlyList<DataSourceDescriptor> DataSources { get; } =
    [
        new DataSourceDescriptor(PressCurveKey, "SP_DataSource_PressCurve", "#F5222D", false, DataKind.Curve),
        new DataSourceDescriptor(MaxPressureKey, "SP_DataSource_MaxPressure", "#1677FF", true, DataKind.Value),
        new DataSourceDescriptor(FinalPressureKey, "SP_DataSource_FinalPressure", "#52C41A", false, DataKind.Value),
    ];

    /// <summary>创建默认数据链图（供新建档案与非数据链旧档案补齐）。</summary>
    public static ProcessingGraphDefinition CreateDefaultGraph()
    {
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode
        {
            Id = DefaultSourceNodeId,
            Kind = NodeKind.Source,
            Name = "最大压力",
            InputKey = MaxPressureKey,
            SourceKind = DataKind.Value,
            EditorX = 40,
            EditorY = 80
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = DefaultOutputNodeId,
            Kind = NodeKind.Output,
            Name = DefaultOutputNodeName,
            InputIds = [DefaultSourceNodeId],
            JudgeRange = null,
            ValueLabel = "最大压力",
            ParticipateInOverallJudge = true,
            SortNumber = 1,
            MarkerVisible = false,
            EditorX = 360,
            EditorY = 80
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = DefaultPersistNodeId,
            Kind = NodeKind.Persistence,
            Name = "数据持久化",
            ToolId = PersistToolId,
            InputIds = [DefaultOutputNodeId],
            EditorX = 680,
            EditorY = 80
        });
        return graph;
    }
}
