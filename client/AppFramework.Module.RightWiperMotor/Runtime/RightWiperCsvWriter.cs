using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

public sealed record RightWiperCsvWriteResult(string SingleItemPath, string SummaryPath, string StationSummaryPath);

public sealed class RightWiperCsvWriter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileGates = new(StringComparer.OrdinalIgnoreCase);

    public RightWiperCsvWriteResult Write(
        RightWiperTestSnapshot snapshot,
        IRightWiperProfileSection profile,
        string summaryRoot,
        string operatorName)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(profile);

        DateTime finished = snapshot.FinishedAt;
        string templateDirectory = SanitizeSegment(profile.TemplateVersion, "v1");
        string singlePath = string.Empty;
        string summaryPath = string.Empty;
        string stationSummaryPath = string.Empty;
        if (profile.EnableSingleItemFile)
        {
            string singleDirectory = Path.Combine(
                AppPathPlaceholder.Resolve(profile.DriveLetter),
                templateDirectory,
                SanitizeSegment($"{profile.StationId} {profile.StationName}", "Station"),
                finished.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            singlePath = UniquePath(Path.Combine(
                singleDirectory,
                $"{SanitizeSegment(snapshot.SerialNumber, "NoSerial")} {finished:yyyy-MM-dd HHmmss}.csv"));
            WriteAllText(singlePath, BuildSingleItem(snapshot, profile, operatorName));
        }

        if (profile.EnableDailySummaryFile || profile.EnableStationSummaryFile)
        {
            string summaryDirectory = Path.Combine(
                AppPathPlaceholder.Resolve(summaryRoot),
                templateDirectory,
                SanitizeSegment(snapshot.ProfileName, "Archive"),
                finished.ToString("yyyy", CultureInfo.InvariantCulture),
                finished.ToString("MM", CultureInfo.InvariantCulture),
                finished.ToString("dd", CultureInfo.InvariantCulture));
            string summaryContent = BuildSummary(snapshot, profile, operatorName);
            if (profile.EnableDailySummaryFile)
            {
                summaryPath = Path.Combine(summaryDirectory, $"{finished:yyyy-MM-dd}_汇总.csv");
                AppendSummary(summaryPath, summaryContent);
            }

            if (profile.EnableStationSummaryFile)
            {
                stationSummaryPath = Path.Combine(
                    summaryDirectory,
                    $"{snapshot.StationNumber}#工位",
                    $"{finished:yyyy-MM-dd}_{snapshot.StationNumber}#工位汇总.csv");
                AppendSummary(stationSummaryPath, summaryContent);
            }
        }

        return new RightWiperCsvWriteResult(singlePath, summaryPath, stationSummaryPath);
    }

    private static string BuildSingleItem(
        RightWiperTestSnapshot snapshot,
        IRightWiperProfileSection profile,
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
            // 测试软件版本恒取当前程序版本（档案不再维护该字段）
            AppInfoStore.Current.Version,
            snapshot.FinishedAt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(profile.PcName) ? Environment.MachineName : profile.PcName,
            Status(snapshot.OverallOk),
        ])).Append("\r\n");
        content.Append(Row([.. new string[11]])).Append("\r\n");
        content.Append(Row(["TestDescription", "TestItemName", "Unit", "USL", "LSL", "ResultValue", "Status", "Detail", "", "", ""])).Append("\r\n");

        // 固定格式文件的明细顺序与 DTAMS 上传协议一致，不随主页显示顺序变化。
        if (profile is RightWiperVisionProfileSection vision)
        {
            AppendDetail(content, "空载转速（有速度闭环）", "rpm", Numeric(snapshot, vision.ClosedLoopSpeed));
            AppendDetail(content, "空载电流（有速度闭环）", "mA", Numeric(snapshot, vision.ClosedLoopCurrent));
            AppendDetail(content, "边刷停位置角度", "°", Numeric(snapshot, vision.ZeroLocationAngle));
            AppendDetail(content, "静态电流", "mA", Numeric(snapshot, vision.StaticCurrent));
            AppendDetail(content, "右边刷外摆到位电位器电压", "mV", Numeric(snapshot, vision.LayoutVoltage));
            AppendDetail(content, "右边刷收回到位电位器电压", "mV", Numeric(snapshot, vision.TakebackVoltage));
            AppendDetail(content, "右边刷收回过程电流", "mA", Numeric(snapshot, vision.TakebackCurrent));
            AppendDetail(content, "边刷停位霍尔功能是否正常检测", "", Boolean(snapshot.TakebackHallPassed));
            AppendDetail(content, "负载转速（无速度闭环）", "rpm", Numeric(snapshot, vision.LoadSpeed));
            AppendDetail(content, "负载电流（无速度闭环）", "mA", Numeric(snapshot, vision.LoadCurrent));
            AppendDetail(content, "旋向检测", "", Boolean(snapshot.RotationDirectionPassed));
            return content.ToString();
        }

        RightWiperProfileSection height = (RightWiperProfileSection)profile;
        AppendDetail(content, "正转-负载转速", "rpm", Numeric(snapshot, height.LoadSpeed));
        AppendDetail(content, "正转-空载电流", "mA", Numeric(snapshot, height.ForwardNoLoadCurrent));
        AppendDetail(content, "反转-空载电流", "mA", Numeric(snapshot, height.ReverseNoLoadCurrent));
        AppendDetail(content, "静态电流", "mA", Numeric(snapshot, height.StaticCurrent));
        AppendDetail(content, "右边刷外摆到位电位器电压", "mV", Numeric(snapshot, height.LayoutVoltage));
        AppendDetail(content, "右边刷收回到位电位器电压", "mV", Numeric(snapshot, height.TakebackVoltage));
        AppendDetail(content, "右边刷收回过程电流", "mA", Numeric(snapshot, height.TakebackCurrent));
        AppendDetail(content, "测高", "mm", Numeric(snapshot, height.HeightDiff));
        return content.ToString();
    }

    private static void AppendDetail(StringBuilder content, string name, string unit, CsvValue value)
    {
        content.Append(Row([name, name, unit, value.Usl, value.Lsl, value.Value, value.Status, "", "", "", ""])).Append("\r\n");
    }

    private static string BuildSummary(
        RightWiperTestSnapshot snapshot,
        IRightWiperProfileSection profile,
        string operatorName)
    {
        List<CsvValue> values;
        List<string> names;
        if (profile is RightWiperVisionProfileSection vision)
        {
            values =
            [
                Numeric(snapshot, vision.StaticCurrent),
                Numeric(snapshot, vision.ClosedLoopSpeed),
                Numeric(snapshot, vision.ClosedLoopCurrent),
                Boolean(snapshot.TakebackHallPassed),
                Boolean(snapshot.RotationDirectionPassed),
                Numeric(snapshot, vision.LoadSpeed),
                Numeric(snapshot, vision.LoadCurrent),
                Numeric(snapshot, vision.LayoutVoltage),
                Numeric(snapshot, vision.TakebackCurrent),
                Numeric(snapshot, vision.TakebackVoltage),
                Numeric(snapshot, vision.ZeroLocationAngle),
            ];
            names =
            [
                vision.StaticCurrent.TestName,
                vision.ClosedLoopSpeed.TestName,
                vision.ClosedLoopCurrent.TestName,
                "边刷停位霍尔功能是否正常检测",
                "旋向检测",
                vision.LoadSpeed.TestName,
                vision.LoadCurrent.TestName,
                vision.LayoutVoltage.TestName,
                vision.TakebackCurrent.TestName,
                vision.TakebackVoltage.TestName,
                vision.ZeroLocationAngle.TestName,
            ];
        }
        else
        {
            IReadOnlyList<RightWiperNumericItemSetting> settings = profile.GetNumericItems();
            values = [.. settings.Select(setting => Numeric(snapshot, setting))];
            names = [.. settings.Select(setting => setting.TestName)];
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
