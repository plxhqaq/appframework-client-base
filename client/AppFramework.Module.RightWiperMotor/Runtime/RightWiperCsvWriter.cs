using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using AppFramework.Core.AppInfo;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

public sealed record RightWiperCsvWriteResult(string SingleItemPath, string SummaryPath, string StationSummaryPath);

public sealed class RightWiperCsvWriter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates = new(StringComparer.OrdinalIgnoreCase);

    public RightWiperCsvWriteResult Write(
        RightWiperTestSnapshot snapshot,
        RightWiperProfileSection profile,
        string summaryRoot,
        string operatorName)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(profile);

        DateTime finished = snapshot.FinishedAt;
        string singleDirectory = Path.Combine(
            profile.DriveLetter,
            SanitizeSegment($"{profile.StationId} {profile.StationName}", "Station"),
            finished.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        string singlePath = UniquePath(Path.Combine(
            singleDirectory,
            $"{SanitizeSegment(snapshot.SerialNumber, "NoSerial")} {finished:yyyy-MM-dd HHmmss}.csv"));
        string summaryDirectory = Path.Combine(
            summaryRoot,
            SanitizeSegment(snapshot.ProfileName, "Archive"),
            finished.ToString("yyyy", CultureInfo.InvariantCulture),
            finished.ToString("MM", CultureInfo.InvariantCulture),
            finished.ToString("dd", CultureInfo.InvariantCulture));
        string summaryPath = Path.Combine(summaryDirectory, $"{finished:yyyy-MM-dd}_汇总.csv");
        string stationSummaryPath = Path.Combine(
            summaryDirectory,
            $"{snapshot.StationNumber}#工位",
            $"{finished:yyyy-MM-dd}_{snapshot.StationNumber}#工位汇总.csv");

        string singleContent = BuildSingleItem(snapshot, profile, operatorName);
        WriteAllText(singlePath, singleContent);
        AppendSummary(summaryPath, BuildSummary(snapshot, profile, operatorName));
        AppendSummary(stationSummaryPath, BuildSummary(snapshot, profile, operatorName));
        return new RightWiperCsvWriteResult(singlePath, summaryPath, stationSummaryPath);
    }

    private static string BuildSingleItem(
        RightWiperTestSnapshot snapshot,
        RightWiperProfileSection profile,
        string operatorName)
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
            string.IsNullOrWhiteSpace(profile.TestSoftwareRevision) ? AppInfoStore.Current.Version : profile.TestSoftwareRevision,
            snapshot.FinishedAt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(profile.PcName) ? Environment.MachineName : profile.PcName,
            Status(snapshot.OverallOk),
        ])).Append("\r\n");
        content.Append(Row([.. new string[11]])).Append("\r\n");
        content.Append(Row(["TestDescription", "TestItemName", "Unit", "USL", "LSL", "ResultValue", "Status", "Detail", "", "", ""])).Append("\r\n");

        AppendDetail(content, "空载转速（有速度闭环）", "rpm", Numeric(snapshot, profile.ClosedLoopSpeed));
        AppendDetail(content, "空载电流（有速度闭环）", "mA", Numeric(snapshot, profile.ClosedLoopCurrent));
        AppendDetail(content, "边刷停位置角度", "°", Numeric(snapshot, profile.ZeroLocationAngle));
        AppendDetail(content, "静态电流", "mA", Numeric(snapshot, profile.StaticCurrent));
        AppendDetail(content, "右边刷外摆到位电位器电压", "mV", Numeric(snapshot, profile.LayoutVoltage));
        AppendDetail(content, "右边刷收回到位电位器电压", "mV", Numeric(snapshot, profile.TakebackVoltage));
        AppendDetail(content, "右边刷收回过程电流", "mA", Numeric(snapshot, profile.TakebackCurrent));
        AppendDetail(content, "边刷停位霍尔功能是否正常检测", "", Boolean(snapshot.TakebackHallPassed));
        AppendDetail(content, "负载转速（无速度闭环）", "rpm", Numeric(snapshot, profile.LoadSpeed));
        AppendDetail(content, "负载电流（无速度闭环）", "mA", Numeric(snapshot, profile.LoadCurrent));
        AppendDetail(content, "旋向检测", "", Boolean(snapshot.RotationDirectionPassed));
        return content.ToString();
    }

    private static void AppendDetail(StringBuilder content, string name, string unit, CsvValue value)
    {
        content.Append(Row([name, name, unit, value.Usl, value.Lsl, value.Value, value.Status, "", "", "", ""])).Append("\r\n");
    }

    private static string BuildSummary(
        RightWiperTestSnapshot snapshot,
        RightWiperProfileSection profile,
        string operatorName)
    {
        List<CsvValue> values =
        [
            Numeric(snapshot, profile.StaticCurrent),
            Numeric(snapshot, profile.ClosedLoopSpeed),
            Numeric(snapshot, profile.ClosedLoopCurrent),
            Boolean(snapshot.TakebackHallPassed),
            Boolean(snapshot.RotationDirectionPassed),
            Numeric(snapshot, profile.LoadSpeed),
            Numeric(snapshot, profile.LoadCurrent),
            Numeric(snapshot, profile.LayoutVoltage),
            Numeric(snapshot, profile.TakebackCurrent),
            Numeric(snapshot, profile.TakebackVoltage),
            Numeric(snapshot, profile.ZeroLocationAngle),
        ];
        List<string> names =
        [
            profile.StaticCurrent.TestName,
            profile.ClosedLoopSpeed.TestName,
            profile.ClosedLoopCurrent.TestName,
            "边刷停位霍尔功能是否正常检测",
            "旋向检测",
            profile.LoadSpeed.TestName,
            profile.LoadCurrent.TestName,
            profile.LayoutVoltage.TestName,
            profile.TakebackCurrent.TestName,
            profile.TakebackVoltage.TestName,
            profile.ZeroLocationAngle.TestName,
        ];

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

    private static CsvValue Numeric(RightWiperTestSnapshot snapshot, RightWiperNumericItemSetting setting)
    {
        RightWiperNumericTestResult? result = snapshot.NumericResults.FirstOrDefault(item => item.TestName == setting.TestName);
        if (result?.IsOk is not bool isOk)
        {
            return new CsvValue("N/A", "N/A", "N/A", "", "", "N/A");
        }

        RangeCollection ranges = RangeCollection.Parse(result.RangeText);
        RangeSegment? segment = ranges.Segments.Count == 1 ? ranges.Segments[0] : null;
        string number = result.Value?.ToString("G", CultureInfo.InvariantCulture) ?? "N/A";
        return new CsvValue(
            number,
            number,
            Status(isOk),
            segment is null ? "" : segment.High.ToString("G", CultureInfo.InvariantCulture),
            segment is null ? "" : segment.Low.ToString("G", CultureInfo.InvariantCulture),
            segment is null ? result.RangeText.Replace(',', ':') : $"[{segment.Low.ToString("G", CultureInfo.InvariantCulture)}:{segment.High.ToString("G", CultureInfo.InvariantCulture)}]");
    }

    private static CsvValue Boolean(bool? value) => value is bool passed
        ? new CsvValue(passed ? "true" : "false", passed ? "true" : "false", Status(passed), "", "", "true/false")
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
                using (StreamReader reader = new(key, Encoding.UTF8))
                {
                    string? firstLine = reader.ReadLine();
                    if (!string.Equals(firstLine, header.TrimEnd('\r', '\n'), StringComparison.Ordinal))
                    {
                        string rotated = Path.Combine(Path.GetDirectoryName(key)!, $"{Path.GetFileNameWithoutExtension(key)}_{DateTime.Now:yyyyMMddHHmmssfff}.csv");
                        File.Move(key, UniquePath(rotated));
                    }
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
