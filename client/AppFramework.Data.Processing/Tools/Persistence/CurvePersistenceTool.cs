using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Data.Processing.Tools.Persistence
{
    /// <summary>
    /// 曲线数据持久化工具（数据持久化分区，数据链终点节点）。
    /// 单条曲线专用：取唯一上游曲线输出，装配为一条曲线持久化条目
    /// （可设置是否输出到「数据图片合成」xlsx），
    /// 经引擎汇总到 <see cref="GraphExecutionResult.PersistenceRequests"/> 供保存链路消费。
    /// 每条曲线连接一个本工具节点；其余载荷（点/数值/文本/测试项）请用「数据持久化」工具。
    /// 曲线名称（CSV/xlsx/历史预览）取上游节点名，与「数据持久化」工具命名口径一致；
    /// 界面图例显示名称不属本工具职责，由「曲线输出」后处理节点（取本节点名）决定。
    /// 界面显示（颜色/是否显示到图表）不属本工具职责，由「曲线输出」后处理节点决定。
    /// 输入：1 条上游曲线；输出：无（终点）。
    /// 参数：exportXlsx(bool=true)。
    /// </summary>
    public sealed class CurvePersistenceTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Persist.CurveSink";

        /// <inheritdoc />
        public string DisplayName => "曲线数据持久化";

        /// <inheritdoc />
        public string Description => "收集单条上游曲线用于数据保存（每条曲线一个节点；界面显示颜色请用「曲线输出」工具）。参数：exportXlsx=输出到Excel文件(默认true)";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Persistence;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.None;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Single(DataKind.Curve);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            if (!MovingAverageFilterTool.TryGetCurve(context, out CurveData? curve, out ToolResult? fail))
            {
                return fail!;
            }

            // 曲线名称取上游节点名（与「数据持久化」工具一致）；无上游名时回退本节点名
            string sourceName = context.InputNames.Count > 0 && !string.IsNullOrWhiteSpace(context.InputNames[0])
                ? context.InputNames[0]
                : !string.IsNullOrWhiteSpace(context.NodeName)
                    ? context.NodeName
                    : DisplayName;

            bool exportXlsx = bool.TryParse(
                MovingAverageFilterTool.GetString(context, "exportXlsx", "true"), out bool export) && export;

            PersistenceRequest request = new();
            request.Entries.Add(new PersistenceEntry
            {
                SourceName = sourceName,
                Kind = DataKind.Curve,
                Curve = curve,
                ExportToXlsx = exportXlsx,
            });

            return ToolResult.Success(null, persistence: request);
        }
    }
}
