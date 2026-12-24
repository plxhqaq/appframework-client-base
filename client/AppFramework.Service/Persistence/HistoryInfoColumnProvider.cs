using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.IO;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;

namespace AppFramework.Service.Persistence;

/// <summary>
/// 模块自定义导出列信息（Service 层本地类型，避免 Service ↔ Module 循环引用）。
/// 调用方（AppFramework 主项目）从模块的 <c>ExportColumnDescriptor</c> 映射而来。
/// </summary>
/// <param name="HeaderKey">本地化表头键</param>
/// <param name="ValueExtractor">值提取器：(HistoryRecord, payload?) → 字符串</param>
public sealed record ExportColumnInfo(string HeaderKey, Func<HistoryRecord, object?, string> ValueExtractor);

/// <summary>
/// 历史记录通用信息 CSV 列定义共享提供者（9 列基础 + 模块自定义扩展列，列表导出/通用信息 CSV/Zip 包根文件共用）。
/// </summary>
public static class HistoryInfoColumnProvider
{
    /// <summary>
    /// 获取通用信息表头（9 列基础）。
    /// </summary>
    public static string[] GetHeaders()
    {
        return GetHeaders(null);
    }

    /// <summary>
    /// 获取包含模块自定义列的完整表头（9 列基础 + extraColumns）。
    /// </summary>
    public static string[] GetHeaders(IEnumerable<ExportColumnInfo>? extraColumns)
    {
        List<string> headers =
        [
            LanguageManager.Instance["RQW_SerialNumberHeader"],
            LanguageManager.Instance["RQW_TestResultHeader"],
            LanguageManager.Instance["RQW_WorkStationNumberHeader"],
            LanguageManager.Instance["RQW_ArchiveNameHeader"],
            LanguageManager.Instance["RQW_TestTimeHeader"],
            LanguageManager.Instance["RQW_RunTimeSecondsHeader"],
            LanguageManager.Instance["RQW_TestFilePathHeader"],
            LanguageManager.Instance["RQW_TestTypeHeader"],
            LanguageManager.Instance["RQW_TestUserHeader"],
        ];

        if (extraColumns is not null)
        {
            foreach (ExportColumnInfo col in extraColumns)
            {
                headers.Add(LanguageManager.Instance[col.HeaderKey]);
            }
        }

        return [.. headers];
    }

    /// <summary>
    /// 获取单条记录的通用信息行值（9 列基础）。
    /// </summary>
    public static string[] GetValues(HistoryRecord record, object? payload)
    {
        return GetValues(record, payload, null);
    }

    /// <summary>
    /// 获取包含模块自定义列值的完整行数据（9 列基础 + extraColumns）。
    /// </summary>
    public static string[] GetValues(HistoryRecord record, object? payload, IEnumerable<ExportColumnInfo>? extraColumns)
    {
        List<string> values =
        [
            record.SerialNumber,
            ResultTypeValues.GetDisplayName(record.Result),
            record.WorkStationNumber,
            record.ArchiveName,
            record.RecordTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            record.RunTimeSeconds.ToString(),
            record.TestFileSavePath,
            record.ModuleId ?? string.Empty,
            record.OperatorName ?? string.Empty,
        ];

        if (extraColumns is not null)
        {
            foreach (ExportColumnInfo col in extraColumns)
            {
                values.Add(col.ValueExtractor(record, payload));
            }
        }

        return [.. values];
    }

    /// <summary>
    /// 构建历史记录导出行（列名已本地化，9 列基础）。
    /// </summary>
    public static List<Dictionary<string, object>> BuildRows(IReadOnlyList<HistoryRecord> records)
    {
        return BuildRows(records, null);
    }

    /// <summary>
    /// 构建包含模块自定义列的历史记录导出行（9 列基础 + extraColumns）。
    /// </summary>
    public static List<Dictionary<string, object>> BuildRows(IReadOnlyList<HistoryRecord> records, IEnumerable<ExportColumnInfo>? extraColumns)
    {
        string[] headers = GetHeaders(extraColumns);
        return records.Select(record =>
        {
            string[] values = GetValues(record, null, extraColumns);
            Dictionary<string, object> row = new(headers.Length);
            for (int i = 0; i < headers.Length; i++)
            {
                row[headers[i]] = i < values.Length ? values[i] : string.Empty;
            }
            return row;
        }).ToList();
    }

    /// <summary>
    /// 写历史记录通用信息 CSV（9 列基础格式）。
    /// </summary>
    public static void WriteCsv(IReadOnlyList<HistoryRecord> records, string filePath)
    {
        WriteCsv(records, filePath, null);
    }

    /// <summary>
    /// 写包含模块自定义列的通用信息 CSV（9 列基础 + extraColumns）。
    /// </summary>
    public static void WriteCsv(IReadOnlyList<HistoryRecord> records, string filePath, IEnumerable<ExportColumnInfo>? extraColumns)
    {
        string[] headers = GetHeaders(extraColumns);
        FileIo.WriteStream(filePath, stream =>
        {
            using StreamWriter writer = new(stream, System.Text.Encoding.UTF8);
            // 写入表头
            writer.WriteLine(string.Join(",", headers.Select(h => $"\"{h}\"")));

            // 写入数据行
            foreach (HistoryRecord record in records)
            {
                string[] values = GetValues(record, null, extraColumns);
                writer.WriteLine(string.Join(",", values.Select(v => $"\"{v.Replace("\"", "\"\"")}\"")));
            }
        });
    }
}
