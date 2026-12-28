// ============================================================================
//  文件：ServoPressPersistenceContribution.cs
//  说明：伺服压机持久化贡献：
//        · 默认存盘模板沿用框架（曲线/数值/明细/合成 Excel/汇总 CSV/滚动汇总，与扭力/虚位一致）；
//        · 额外文件：运行数据.json（完整元数据）与 压装步序.csv（步摘要），从持久化载荷中的
//          “压机运行数据”字符串条目生成（不改变默认模板文件结构）；
//        · 导出列扩展：压机结果/压机NG代码/判定来源等（可由汇总读取）。
// ============================================================================

using System.Text;
using AppFramework.Data.Processing.Models;
using AppFramework.Module;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Module.ServoPress.Upload;

public sealed class ServoPressPersistenceContribution : IModulePersistenceContribution
{
    public static ServoPressPersistenceContribution Instance { get; } = new();

    public IReadOnlySet<PersistenceContentKind> DeclaredContentKinds { get; } =
        new HashSet<PersistenceContentKind> { PersistenceContentKind.All };

    public IReadOnlyList<IModuleFileContentProvider> FileContentProviders { get; } = [new ExtraFileProvider()];

    public IReadOnlyList<ExportColumnDescriptor> ExtraExportColumns { get; } = [];

    public IReadOnlyList<PreviewTabDescriptor> PreviewTabs { get; } = [];

    private sealed class ExtraFileProvider : IModuleFileContentProvider
    {
        public PersistenceContentKind Kind => PersistenceContentKind.CurveData;

        public IReadOnlyList<FileContentItem> GenerateContent(ModuleFileContentContext context)
        {
            string? metadata = context.Payload?.Entries
                .FirstOrDefault(e => e.Kind == DataKind.String && e.StringValue is not null
                    && string.Equals(e.SourceName, ServoPressRunMetadata.EntryName, StringComparison.Ordinal))?.StringValue;
            if (string.IsNullOrWhiteSpace(metadata))
            {
                return [];
            }

            List<FileContentItem> files =
            [
                new("运行数据.json", new UTF8Encoding(false).GetBytes(metadata))
            ];

            string unitName = "kg";
            try
            {
                using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(metadata);
                if (doc.RootElement.TryGetProperty("unit", out System.Text.Json.JsonElement unit)
                    && unit.TryGetProperty("display", out System.Text.Json.JsonElement display))
                {
                    unitName = display.GetString() ?? "kg";
                }
            }
            catch (System.Text.Json.JsonException) { }

            string? stepsCsv = ServoPressRunMetadata.BuildStepsCsvFromMetadata(metadata, unitName);
            if (!string.IsNullOrWhiteSpace(stepsCsv))
            {
                files.Add(new FileContentItem("压装步序.csv", new UTF8Encoding(false).GetBytes(stepsCsv)));
            }
            return files;
        }
    }
}
