using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Data.Processing.Tools.Persistence
{
    /// <summary>
    /// 数据持久化工具（数据持久化分区，数据链终点节点）。
    /// 收集全部上游节点的输出载荷（点集/数值/字符串/测试项结果），
    /// 按实际载荷自动装配为持久化条目（<see cref="PersistenceEntry"/>），经引擎汇总到
    /// <see cref="GraphExecutionResult.PersistenceRequests"/> 供外部保存链路（实时存盘/数据库存档）消费。
    /// 曲线载荷请用「曲线数据持久化」工具（每条曲线一个节点，可设置输出Excel；界面显示颜色请用「曲线输出」工具）。
    /// 输入：不限类型、不限上游数量（可有多个上游节点）；输出：无（终点）。
    /// 参数：saveScreenshot(bool=false，是否保存工位截图；默认不开，截图与曲线/数据不是同一量级，现场需要时再手动开启)。
    /// </summary>
    public sealed class DataPersistenceTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Persist.DataSink";

        /// <inheritdoc />
        public string DisplayName => "数据持久化";

        /// <inheritdoc />
        public string Description => "收集所选上游节点的输出用于数据保存（可多上游、按实际载荷自动转换为点/数值/文本/测试项条目；曲线请用「曲线数据持久化」工具）。参数：saveScreenshot=是否保存工位截图(默认false)";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Persistence;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.None;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Unrestricted;

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            bool saveScreenshot = bool.TryParse(
                MovingAverageFilterTool.GetString(context, "saveScreenshot", "false"), out bool parsed) && parsed;

            PersistenceRequest request = new() { SaveScreenshot = saveScreenshot };

            for (int i = 0; i < context.Inputs.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                NodeOutput input = context.Inputs[i];
                string sourceName = i < context.InputNames.Count ? context.InputNames[i] : $"输入{i + 1}";

                // 逐载荷装配条目；测试项载荷已含判定值等完整信息，存在时不再单独生成数值条目
                List<PersistenceEntry> entries = [];
                if (input.TestItem is not null)
                {
                    entries.Add(new PersistenceEntry { SourceName = sourceName, Kind = DataKind.TestItem, TestItem = input.TestItem });
                }
                else if (input.Value is not null)
                {
                    entries.Add(new PersistenceEntry { SourceName = sourceName, Kind = DataKind.Value, Value = input.Value });
                }

                if (input.Points is not null)
                {
                    entries.Add(new PersistenceEntry { SourceName = sourceName, Kind = DataKind.Points, Points = input.Points });
                }

                if (input.StringValue is not null)
                {
                    entries.Add(new PersistenceEntry { SourceName = sourceName, Kind = DataKind.String, StringValue = input.StringValue });
                }

                // 同一上游携带多种载荷时按类型后缀消歧（如“滤波(曲线)”）
                if (entries.Count > 1)
                {
                    foreach (PersistenceEntry entry in entries)
                    {
                        entry.SourceName = $"{sourceName}({DescribeKindSuffix(entry.Kind)})";
                    }
                }

                request.Entries.AddRange(entries);
            }

            return ToolResult.Success(null, persistence: request);
        }

        /// <summary>载荷类型的条目名后缀（多载荷消歧用）</summary>
        private static string DescribeKindSuffix(DataKind kind)
        {
            return kind switch
            {
                DataKind.Points => "点",
                DataKind.Value => "数值",
                DataKind.String => "文本",
                DataKind.TestItem => "测试项",
                _ => kind.ToString()
            };
        }
    }
}
