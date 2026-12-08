using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Service.Persistence;

namespace AppFramework.Module.RightWiperMotor.Runtime;

public sealed record RightWiperCsvWriteResult(string SingleItemPath, string SummaryPath, string StationSummaryPath);

public sealed class RightWiperCsvWriter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="decimalPlaces">
    /// 档案「浮点数精度」小数位；非空时测量值按此位数收敛（与落库/上传同口径），null = 原始精度。
    /// </param>
    public RightWiperCsvWriteResult Write(
        RightWiperTestSnapshot snapshot,
        IRightWiperProfileSection profile,
        string operatorName,
        int? decimalPlaces = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(profile);

        DateTime finished = snapshot.FinishedAt;

        // 单件文件与汇总统一落在档案配置的固定格式上传路径下（不再有单独的汇总根目录与开关）。
        string singleDirectory = Path.Combine(
            AppPathPlaceholder.Resolve(profile.DriveLetter),
            SanitizeSegment($"{profile.StationId} {profile.StationName}", "Station"),
            finished.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        string singlePath = UniquePath(Path.Combine(
            singleDirectory,
            $"{SanitizeSegment(snapshot.SerialNumber, "NoSerial")} {finished:yyyy-MM-dd} {finished:HHmmss}.csv"));
        WriteAllText(singlePath, BuildSingleItem(snapshot, profile, operatorName, decimalPlaces));

        string summaryDirectory = Path.Combine(
            AppPathPlaceholder.Resolve(profile.DriveLetter),
            SanitizeSegment(snapshot.ProfileName, "Archive"),
            finished.ToString("yyyy", CultureInfo.InvariantCulture),
            finished.ToString("MM", CultureInfo.InvariantCulture),
            finished.ToString("dd", CultureInfo.InvariantCulture));
        string summaryContent = BuildSummary(snapshot, profile, operatorName, decimalPlaces);
        string summaryPath = Path.Combine(summaryDirectory, $"{finished:yyyy-MM-dd}_汇总.csv");
        AppendSummary(summaryPath, summaryContent);

        string stationSummaryPath = Path.Combine(
            summaryDirectory,
            $"{snapshot.StationNumber}#工位",
            $"{finished:yyyy-MM-dd}_{snapshot.StationNumber}#工位汇总.csv");
        AppendSummary(stationSummaryPath, summaryContent);

        return new RightWiperCsvWriteResult(singlePath, summaryPath, stationSummaryPath);
    }

    private static string BuildSingleItem(
        RightWiperTestSnapshot snapshot,
        IRightWiperProfileSection profile,
        string operatorName,
        int? decimalPlaces)
    {
        StringBuilder content = new();
        content.Append(Row([profile.StationName, .. new string[10]])).Append("\r\n");
        content.Append(Row(["StationID", "StationName", "SerialNumber", "TaktTime", "TestSite", "OperatorID", "ProjectName", "TestSWRev", "TestDateTime", "PCName", "TestStatus"])).Append("\r\n");
        content.Append(Row([
            profile.StationId,
            profile.StationName,
            snapshot.SerialNumber,
            (snapshot.FinishedAt - snapshot.StartedAt).TotalSeconds.ToString("G", CultureInfo.InvariantCulture),
            profile.TestSite,
            string.IsNullOrWhiteSpace(operatorName) ? (string.IsNullOrWhiteSpace(profile.OperatorId) ? "default" : profile.OperatorId) : operatorName,
            profile.ProjectName,
            // 测试软件版本恒取当前程序版本（档案不再维护该字段）
            AppInfoStore.Current.Version,
            snapshot.FinishedAt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(profile.PcName) ? Environment.MachineName : profile.PcName,
            Status(snapshot.OverallOk),
        ])).Append("\r\n");
        content.Append(Row([.. new string[11]])).Append("\r\n");
        content.Append(Row(["TestDescription", "TestItemName", "Unit", "USL", "LSL", "ResultValue", "Status", "Detail", "", "", ""])).Append("\r\n");

        // 明细顺序与档案显示顺序一致；视觉的两个布尔判定固定排在数值项之后。
        if (profile is RightWiperVisionProfileSection vision)
        {
            AppendOrderedDetails(content, snapshot, vision.GetOrderedNumericItems(), decimalPlaces);
            AppendDetail(content, "旋向检测", string.Empty, Boolean(snapshot.RotationDirectionPassed));
            AppendDetail(content, "边刷停位霍尔功能是否正常检测", string.Empty, Boolean(snapshot.TakebackHallPassed));
            return content.ToString();
        }

        AppendOrderedDetails(content, snapshot, profile.GetOrderedNumericItems(), decimalPlaces);
        return content.ToString();
    }

    private static void AppendOrderedDetails(
        StringBuilder content,
        RightWiperTestSnapshot snapshot,
        IReadOnlyList<RightWiperNumericItemSetting> settings,
        int? decimalPlaces)
    {
        foreach (RightWiperNumericItemSetting setting in settings)
        {
            AppendDetail(content, DetailName(setting.TestName, setting.Unit), setting.Unit, Numeric(snapshot, setting, decimalPlaces));
        }
    }

    private static string DetailName(string testName, string unit)
        => string.IsNullOrEmpty(unit) ? testName : testName.Replace($"/{unit}", string.Empty);

    private static void AppendDetail(StringBuilder content, string name, string unit, CsvValue value)
    {
        content.Append(Row([name, name, unit, value.Usl, value.Lsl, value.Value, value.Status, "", "", "", ""])).Append("\r\n");
    }

    private static string BuildSummary(
        RightWiperTestSnapshot snapshot,
        IRightWiperProfileSection profile,
        string operatorName,
        int? decimalPlaces)
    {
        List<CsvValue> values;
        List<string> names;
        IReadOnlyList<RightWiperNumericItemSetting> settings = profile.GetOrderedNumericItems();
        values = [.. settings.Select(setting => Numeric(snapshot, setting, decimalPlaces))];
        names = [.. settings.Select(setting => setting.TestName)];
        if (profile is RightWiperVisionProfileSection)
        {
            values.Add(Boolean(snapshot.RotationDirectionPassed));
            values.Add(Boolean(snapshot.TakebackHallPassed));
            names.Add("旋向检测");
            names.Add("边刷停位霍尔功能是否正常检测");
        }

        List<string> header = ["测试时间", "工位", "运行时间", "测试用户", "序列号", "总结果"];
        foreach (string name in names)
        {
            string safeName = name.Replace(',', '-');
            header.AddRange([safeName, $"{safeName}范围", $"{safeName}结果"]);
        }

        List<string> row =
        [
            snapshot.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            $"{snapshot.StationNumber}#工位",
            (snapshot.FinishedAt - snapshot.StartedAt).TotalSeconds.ToString("F3", CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(operatorName) ? (string.IsNullOrWhiteSpace(profile.OperatorId) ? "default" : profile.OperatorId) : operatorName,
            snapshot.SerialNumber,
            Status(snapshot.OverallOk),
        ];
        foreach (CsvValue value in values)
        {
            row.AddRange([value.SummaryValue, value.Range, value.Status]);
        }

        return Row(header) + "\r\n" + Row(row) + "\r\n";
    }

    private static CsvValue Numeric(
        RightWiperTestSnapshot snapshot,
        RightWiperNumericItemSetting setting,
        int? decimalPlaces)
    {
        RightWiperNumericTestResult? result = snapshot.NumericResults.FirstOrDefault(item => item.TestName == setting.TestName);
        if (result?.IsOk is not bool isOk)
        {
            return new CsvValue("N/A", "N/A", "N/A", "", "", "N/A");
        }

        // 与老程序一致：范围列只把逗号换成冒号，保留档案里的分号等原文。
        RangeSegment? segment = RangeCollection.Parse(result.RangeText).Segments.FirstOrDefault();
        string number = result.Value is { } raw ? FormatValue(raw, decimalPlaces) : "N/A";
        return new CsvValue(
            number,
            number,
            Status(isOk),
            segment is null ? "" : segment.High.ToString("G", CultureInfo.InvariantCulture),
            segment is null ? "" : segment.Low.ToString("G", CultureInfo.InvariantCulture),
            result.RangeText.Replace(',', ':'));
    }

    /// <summary>
    /// 测量值落盘格式：跟随档案浮点精度（Math.Round 后按 # 截到该位数，不补零），
    /// null 时沿用原始精度 "G"。Float 读入的测高值不收敛会带出单精度尾差。
    /// </summary>
    private static string FormatValue(double value, int? decimalPlaces)
    {
        if (decimalPlaces is not { } places)
        {
            return value.ToString("G", CultureInfo.InvariantCulture);
        }

        double rounded = SavedValueRounding.Round(value, places);
        string format = places > 0 ? "0." + new string('#', places) : "0";
        return rounded.ToString(format, CultureInfo.InvariantCulture);
    }

    // 老程序布尔判定写数值：合格 5.0、不合格 50.0，范围 [0,10]。
    private static CsvValue Boolean(bool? value) => value is bool passed
        ? new CsvValue(passed ? "5" : "50", passed ? "5" : "50", Status(passed), "10", "0", "[0:10];")
        : new CsvValue("N/A", "N/A", "N/A", "", "", "N/A");

    private static void AppendSummary(string path, string content)
    {
        string key = Path.GetFullPath(path);
        FileGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1)).Wait();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(key)!);
            string header = content[..(content.IndexOf("\r\n", StringComparison.Ordinal) + 2)];
            if (File.Exists(key))
            {
                // 先读完并关闭读取句柄再改名：Windows 下文件仍被本进程打开时 Move 会报“另一进程正在使用”。
                string? firstLine;
                using (StreamReader reader = new(key, Encoding.UTF8))
                {
                    firstLine = reader.ReadLine();
                }

                if (!string.Equals(firstLine, header.TrimEnd('\r', '\n'), StringComparison.Ordinal))
                {
                    string rotated = Path.Combine(Path.GetDirectoryName(key)!, $"{Path.GetFileNameWithoutExtension(key)}_{DateTime.Now:yyyyMMddHHmmssfff}.csv");
                    MoveWithRetry(key, UniquePath(rotated));
                }
            }

            using StreamWriter writer = new(key, true, new UTF8Encoding(false));
            if (writer.BaseStream.Length == 0)
            {
                writer.Write(header);
            }

            writer.Write(content[(header.Length)..]);
        }
        finally
        {
            FileGates[key].Release();
        }
    }

    private static void WriteAllText(string path, string content)
    {
        string key = Path.GetFullPath(path);
        FileGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1)).Wait();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(key)!);
            using StreamWriter writer = new(key, false, new UTF8Encoding(false));
            writer.Write(content);
        }
        finally
        {
            FileGates[key].Release();
        }
    }

    // 轮转旧汇总时文件可能被外部程序（Excel、杀毒扫描）短暂占用，重试几次再放弃。
    private static void MoveWithRetry(string source, string destination)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, destination);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        string directory = Path.GetDirectoryName(path)!;
        string stem = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int index = 1; ; index++)
        {
            string candidate = Path.Combine(directory, $"{stem}({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string SanitizeSegment(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(character => invalid.Contains(character) ? '_' : character)).Trim().TrimEnd('.');
    }

    private static string Status(bool passed) => passed ? "PASS" : "FAIL";

    private static string Row(IEnumerable<string> values) => string.Join(",", values.Select(Escape));

    private static string Escape(string value)
    {
        string safe = value ?? string.Empty;
        return safe.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + safe.Replace("\"", "\"\"") + "\""
            : safe;
    }

    private sealed record CsvValue(string Value, string SummaryValue, string Status, string Usl, string Lsl, string Range);
}
