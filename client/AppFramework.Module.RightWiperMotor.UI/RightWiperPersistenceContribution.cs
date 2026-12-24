using System.Globalization;
using System.IO;
using System.Text;
using AppFramework.Core.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Module;

namespace AppFramework.Module.RightWiperMotor.UI;

/// <summary>
/// 右边刷（测高/视觉）持久化贡献：预览只保留测试项；
/// Zip 导出按本模块声明的结构产出（固定格式上传文件 + 测试项清单），
/// 由框架按测试类型分组打包，无需框架识别本模块。
/// </summary>
internal sealed class RightWiperPersistenceContribution : IModulePersistenceContribution
{
    public static RightWiperPersistenceContribution Instance { get; } = new();

    public IReadOnlySet<PersistenceContentKind> DeclaredContentKinds { get; } =
        new HashSet<PersistenceContentKind> { PersistenceContentKind.All };

    public IReadOnlyList<IModuleFileContentProvider> FileContentProviders { get; } = [];

    public IReadOnlyList<ExportColumnDescriptor> ExtraExportColumns { get; } = [];

    public IReadOnlyList<PreviewTabDescriptor> PreviewTabs { get; } =
        [new PreviewTabDescriptor("Items", "RQW_PreviewTab_Items", null)];

    public IReadOnlyList<FileContentItem> CreateExportFiles(ModuleExportContext context)
    {
        List<FileContentItem> files = [];

        // 固定格式上传文件：记录里保存了落盘路径，导出时按原文件附带（现场可直接拿去做上传）。
        if (!string.IsNullOrWhiteSpace(context.TestFileSavePath) && FileIo.Exists(context.TestFileSavePath))
        {
            files.Add(new FileContentItem(
                Path.GetFileName(context.TestFileSavePath),
                FileIo.ReadAllBytes(context.TestFileSavePath)));
        }

        // 测试项清单：只导出测试项，不含图表/曲线等数据链中间产物。
        IReadOnlyList<TestItemResult> items = context.Payload?.ItemResults ?? [];
        if (items.Count > 0)
        {
            files.Add(new FileContentItem("测试项.csv", BuildItemsCsv(context, items)));
        }

        return files;
    }

    private static byte[] BuildItemsCsv(ModuleExportContext context, IReadOnlyList<TestItemResult> items)
    {
        StringBuilder content = new();
        content.Append(Row(["ArchiveName", "SerialNumber", "StationNumber", "RecordTime"]))
            .Append("\r\n");
        content.Append(Row([
            context.ArchiveName,
            context.SerialNumber,
            context.StationNumber,
            context.RecordTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        ])).Append("\r\n");
        content.Append("\r\n");
        content.Append(Row(["测试项", "单位", "判定值", "下限", "上限", "结果", "等级", "备注"])).Append("\r\n");
        foreach (TestItemResult item in items)
        {
            content.Append(Row([
                item.ItemName,
                item.Unit ?? string.Empty,
                Number(item.Value),
                Number(item.MinValue),
                Number(item.MaxValue),
                !item.IsJudged ? "-" : item.IsOk ? "PASS" : "FAIL",
                item.Level ?? string.Empty,
                item.Remark ?? string.Empty,
            ])).Append("\r\n");
        }

        return new UTF8Encoding(false).GetBytes(content.ToString());
    }

    private static string Number(double? value) =>
        value?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Row(IEnumerable<string> values) => string.Join(",", values.Select(Escape));

    private static string Escape(string value)
    {
        string safe = value ?? string.Empty;
        return safe.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + safe.Replace("\"", "\"\"") + "\""
            : safe;
    }
}
