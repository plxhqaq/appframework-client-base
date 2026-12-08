using System.Text;
using AppFramework.Core.AppInfo;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperCsvWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"RightWiperCsvTests-{Guid.NewGuid():N}");

    [Fact]
    public void Write_PreservesSingleItemLayoutSummaryColumnsAndUtf8WithoutBom()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperTestSnapshot snapshot = CreateSnapshot(profile, "SN,001");
        profile.StationName = "BR,1910";
        RightWiperCsvWriter writer = new();

        RightWiperCsvWriteResult paths = writer.Write(snapshot, profile, "tester");

        byte[] singleBytes = File.ReadAllBytes(paths.SingleItemPath);
        Assert.False(singleBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        string[] singleLines = File.ReadAllLines(paths.SingleItemPath);
        Assert.Equal("\"BR,1910\",,,,,,,,,,", singleLines[0]);
        Assert.Equal(14, singleLines.Length);
        Assert.StartsWith("StationID,StationName,SerialNumber", singleLines[1]);
        Assert.Contains("\"SN,001\"", singleLines[2]);
        Assert.Contains($"{profile.ProjectName},{AppInfoStore.Current.Version},2026/11/27 08:00:01,PC-1,PASS", singleLines[2]);
        Assert.Equal(9, singleLines.Length - 5);
        Assert.Contains("测高", singleLines[13]);
        Assert.Contains("2.1", singleLines[13]);

        string summary = File.ReadAllText(paths.SummaryPath);
        Assert.Equal(33, summary[..summary.IndexOf("\r\n", StringComparison.Ordinal)].Split(',').Length);
        Assert.Contains("[-10:10];", summary);
        Assert.DoesNotContain("N/A", summary);
    }

    [Fact]
    public void Write_AlwaysOutputsSingleItemDailyAndStationSummariesUnderProfilePath()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperTestSnapshot snapshot = CreateSnapshot(profile, "SN-SWITCH");

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(snapshot, profile, "tester");

        Assert.True(File.Exists(paths.SingleItemPath));
        Assert.True(File.Exists(paths.SummaryPath));
        Assert.True(File.Exists(paths.StationSummaryPath));
        Assert.StartsWith(Path.GetFullPath(profile.DriveLetter), Path.GetFullPath(paths.SingleItemPath));
        Assert.StartsWith(Path.GetFullPath(profile.DriveLetter), Path.GetFullPath(paths.SummaryPath));
        Assert.StartsWith(Path.GetFullPath(profile.DriveLetter), Path.GetFullPath(paths.StationSummaryPath));
    }

    [Fact]
    public void Write_UsesOldProgramLayoutWithoutTemplateLevel()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperTestSnapshot snapshot = CreateSnapshot(profile, "SN-LAYOUT");

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(snapshot, profile, "tester");

        // 单件明细：{固定格式路径}\{工位ID 工位名}\{yyyy-MM-dd}\{SN} {yyyy-MM-dd} {HHmmss}.csv，无模板版本目录。
        Assert.Equal(
            Path.Combine(profile.DriveLetter, "ET72005 BR1910 ReportUpload", "2026-11-27"),
            Path.GetDirectoryName(paths.SingleItemPath));
        Assert.Equal("SN-LAYOUT 2026-11-27 080001.csv", Path.GetFileName(paths.SingleItemPath));
        // 汇总与单件共用同一固定格式路径：{路径}\{档案名}\{yyyy}\{MM}\{dd}\{yyyy-MM-dd}_汇总.csv 与 {N}#工位 子目录。
        Assert.Equal(
            Path.Combine(profile.DriveLetter, "档案", "2026", "11", "27"),
            Path.GetDirectoryName(paths.SummaryPath));
        Assert.Equal("2026-11-27_汇总.csv", Path.GetFileName(paths.SummaryPath));
        Assert.Equal("2026-11-27_1#工位汇总.csv", Path.GetFileName(paths.StationSummaryPath));
    }

    [Fact]
    public void Write_ConcurrentAppends_KeepOneHeaderAndEveryRow()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperCsvWriter writer = new();
        string root = profile.DriveLetter;

        Parallel.For(0, 8, index => writer.Write(CreateSnapshot(profile, $"SN-{index}"), profile, "tester"));

        string path = Directory.GetFiles(root, "*_汇总.csv", SearchOption.AllDirectories)
            .Single(file => !file.Contains("#工位", StringComparison.Ordinal));
        string[] lines = File.ReadAllLines(path);
        Assert.Equal(9, lines.Length);
        Assert.StartsWith("测试时间,工位", lines[0]);
        Assert.Equal(8, lines.Skip(1).Count(line => line.Contains("SN-", StringComparison.Ordinal)));
    }

    [Fact]
    public void Write_HeaderChanged_RotatesLockedOldSummaryAndWritesNewHeader()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperCsvWriter writer = new();
        RightWiperCsvWriteResult first = writer.Write(CreateSnapshot(profile, "SN-OLD"), profile, "tester");

        // 模拟列顺序变化（表头不同）：旧汇总必须被轮转，而不是因文件仍被打开而失败。
        profile.NumericItemOrder =
        [
            nameof(RightWiperProfileSection.HeightDiff),
            nameof(RightWiperProfileSection.LoadSpeed),
        ];
        RightWiperCsvWriteResult second = writer.Write(CreateSnapshot(profile, "SN-NEW"), profile, "tester");

        Assert.Equal(first.SummaryPath, second.SummaryPath);
        string directory = Path.GetDirectoryName(second.SummaryPath)!;
        string[] summaries = Directory.GetFiles(directory, "*.csv");
        Assert.Equal(2, summaries.Length);
        Assert.Contains("SN-NEW", File.ReadAllText(second.SummaryPath));
        Assert.DoesNotContain("SN-OLD", File.ReadAllText(second.SummaryPath));
        Assert.Contains(summaries, file => file != second.SummaryPath
            && File.ReadAllText(file).Contains("SN-OLD", StringComparison.Ordinal));
    }

    [Fact]
    public void Write_IncompleteItems_UseNAInsteadOfFalse()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            SerialNumber = "SN-INCOMPLETE",
        };

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(snapshot, profile, string.Empty);

        Assert.Contains("configured-operator", File.ReadAllText(paths.SummaryPath));

        string summary = File.ReadAllText(paths.SummaryPath);
        Assert.Contains("N/A", summary);
        Assert.DoesNotContain("false", summary);
        Assert.DoesNotContain(",false,", summary);
    }

    [Fact]
    public void Write_NumericValuesFollowProfileDecimalPlaces()
    {
        RightWiperProfileSection profile = CreateProfile();
        // float 2.53f 宽化到 double 后是 2.5299999713897705：不收敛会把单精度尾差写进 CSV。
        RightWiperTestSnapshot snapshot = CreateSnapshot(profile, "SN-ROUND") with
        {
            NumericResults = [profile.HeightDiff.Judge((double)2.53f)],
        };
        RightWiperCsvWriter writer = new();

        RightWiperCsvWriteResult raw = writer.Write(snapshot, profile, "tester");
        Assert.Contains("2.5299999713897705", File.ReadAllText(raw.SingleItemPath));

        profile.DriveLetter = Path.Combine(_root, "places5");
        RightWiperCsvWriteResult five = writer.Write(snapshot, profile, "tester", decimalPlaces: 5);
        string details = File.ReadAllText(five.SingleItemPath);
        Assert.Contains("2.53", details);
        Assert.DoesNotContain("2.52999", details);
        Assert.Contains("2.53", File.ReadAllText(five.SummaryPath));

        profile.DriveLetter = Path.Combine(_root, "places2");
        RightWiperCsvWriteResult two = writer.Write(snapshot, profile, "tester", decimalPlaces: 2);
        Assert.Contains("2.53", File.ReadAllText(two.SingleItemPath));
    }

    [Fact]
    public void Write_DetailsAndSummaryFollowNumericItemOrder()
    {
        RightWiperProfileSection profile = CreateProfile();
        profile.NumericItemOrder =
        [
            nameof(RightWiperProfileSection.HeightDiff),
            nameof(RightWiperProfileSection.LoadSpeed),
        ];
        RightWiperTestSnapshot snapshot = CreateSnapshot(profile, "SN-ORDER");

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(snapshot, profile, "tester");

        string[] lines = File.ReadAllLines(paths.SingleItemPath);
        Assert.Equal(14, lines.Length);
        Assert.Contains("测高", lines[5]);
        Assert.DoesNotContain("测高", lines[6]);

        string header = File.ReadAllText(paths.SummaryPath).Split("\r\n")[0];
        string[] columns = header.Split(',');
        Assert.Equal(33, columns.Length);
        Assert.Equal(profile.HeightDiff.TestName, columns[6]);
        Assert.Equal(profile.LoadSpeed.TestName, columns[9]);
    }

    [Fact]
    public void Write_VisionDetailsEndWithBooleanJudgmentsInDisplayOrder()
    {
        RightWiperVisionProfileSection profile = new()
        {
            DriveLetter = Path.Combine(_root, "single"),
            NumericItemOrder =
            [
                nameof(RightWiperVisionProfileSection.TakebackCurrent),
                nameof(RightWiperVisionProfileSection.StaticCurrent),
            ],
        };
        DateTime now = new(2026, 11, 27, 8, 0, 0);
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", now) with
        {
            SerialNumber = "SN-VISION",
            StartedAt = now,
            FinishedAt = now.AddSeconds(1),
            Completed = true,
            OverallOk = true,
            NumericResults = [.. profile.GetNumericItems().Select(item => item.Judge(LowerBound(item.RangeText)))],
            RotationDirectionPassed = true,
            TakebackHallPassed = false,
        };

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(snapshot, profile, "tester");

        string[] lines = File.ReadAllLines(paths.SingleItemPath);
        Assert.Equal(16, lines.Length);
        Assert.Contains("右边刷收回过程电流", lines[5]);
        Assert.Contains("静态电流", lines[6]);
        Assert.Contains("旋向检测", lines[14]);
        Assert.Contains("边刷停位霍尔功能是否正常检测", lines[15]);

        string summary = File.ReadAllText(paths.SummaryPath);
        Assert.Equal(39, summary[..summary.IndexOf("\r\n", StringComparison.Ordinal)].Split(',').Length);
        // 布尔判定按老程序写数值：合格 5、不合格 50，范围 [0:10];。
        Assert.Contains("5,[0:10];,PASS,50,[0:10];,FAIL", summary);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private RightWiperProfileSection CreateProfile() => new()
    {
        DriveLetter = Path.Combine(_root, "single"),
        StationId = "ET72005",
        StationName = "BR1910 ReportUpload",
        TestSoftwareRevision = "SW-1",
        PcName = "PC-1",
        OperatorId = "configured-operator",
    };

    private static double LowerBound(string rangeText) =>
        double.Parse(rangeText[1..].Split(';')[0].Split(',')[0], System.Globalization.CultureInfo.InvariantCulture);

    private static RightWiperTestSnapshot CreateSnapshot(RightWiperProfileSection profile, string serialNumber)
    {
        DateTime now = new(2026, 11, 27, 8, 0, 0);
        RightWiperNumericTestResult[] numeric = profile.GetNumericItems()
            .Select(item => item.Judge(LowerBound(item.RangeText)))
            .ToArray();
        return RightWiperTestSnapshot.Empty(1, "工位1", "档案", now) with
        {
            SerialNumber = serialNumber,
            StartedAt = now,
            FinishedAt = now.AddSeconds(1.234),
            Completed = true,
            OverallOk = true,
            NumericResults = numeric,
        };
    }
}
