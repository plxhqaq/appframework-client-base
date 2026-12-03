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

        RightWiperCsvWriteResult paths = writer.Write(snapshot, profile, Path.Combine(_root, "summary"), "tester");

        byte[] singleBytes = File.ReadAllBytes(paths.SingleItemPath);
        Assert.False(singleBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        string[] singleLines = File.ReadAllLines(paths.SingleItemPath);
        Assert.Equal("\"BR,1910\",,,,,,,,,,", singleLines[0]);
        Assert.Equal(13, singleLines.Length);
        Assert.StartsWith("StationID,StationName,SerialNumber", singleLines[1]);
        Assert.Contains("\"SN,001\"", singleLines[2]);
        Assert.Contains($"{profile.ProjectName},{AppInfoStore.Current.Version},2026/11/27 08:00:01,PC-1,PASS", singleLines[2]);
        Assert.Equal(8, singleLines.Length - 5);
        Assert.Contains("测高", singleLines[12]);
        Assert.Contains("2.1", singleLines[12]);

        string summary = File.ReadAllText(paths.SummaryPath);
        Assert.Equal(30, summary[..summary.IndexOf("\r\n", StringComparison.Ordinal)].Split(',').Length);
        Assert.Contains("[-10:10];", summary);
        Assert.DoesNotContain("N/A", summary);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Write_FileSwitchesControlEachOutputIndependently(
        bool singleItem, bool dailySummary, bool stationSummary)
    {
        RightWiperProfileSection profile = CreateProfile();
        profile.EnableSingleItemFile = singleItem;
        profile.EnableDailySummaryFile = dailySummary;
        profile.EnableStationSummaryFile = stationSummary;
        RightWiperTestSnapshot snapshot = CreateSnapshot(profile, "SN-SWITCH");

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(
            snapshot, profile, Path.Combine(_root, "summary"), "tester");

        Assert.Equal(singleItem, File.Exists(paths.SingleItemPath));
        Assert.Equal(dailySummary, File.Exists(paths.SummaryPath));
        Assert.Equal(stationSummary, File.Exists(paths.StationSummaryPath));
        Assert.Equal(singleItem ? 1 : 0, Directory.Exists(profile.DriveLetter)
            ? Directory.GetFiles(profile.DriveLetter, "*.csv", SearchOption.AllDirectories).Length
            : 0);
        Assert.Equal((dailySummary ? 1 : 0) + (stationSummary ? 1 : 0), Directory.Exists(Path.Combine(_root, "summary"))
            ? Directory.GetFiles(Path.Combine(_root, "summary"), "*.csv", SearchOption.AllDirectories).Length
            : 0);
    }

    [Fact]
    public void Write_UsesOldProgramLayoutWithoutTemplateLevel()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperTestSnapshot snapshot = CreateSnapshot(profile, "SN-LAYOUT");

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(
            snapshot, profile, Path.Combine(_root, "summary"), "tester");

        // 单件明细：{盘符}\{工位ID 工位名}\{yyyy-MM-dd}\{SN} {yyyy-MM-dd} {HHmmss}.csv，无模板版本目录。
        Assert.Equal(
            Path.Combine(profile.DriveLetter, "ET72005 BR1910 ReportUpload", "2026-11-27"),
            Path.GetDirectoryName(paths.SingleItemPath));
        Assert.Equal("SN-LAYOUT 2026-11-27 080001.csv", Path.GetFileName(paths.SingleItemPath));
        // 汇总：{根}\{档案名}\{yyyy}\{MM}\{dd}\{yyyy-MM-dd}_汇总.csv 与 {N}#工位 子目录。
        Assert.Equal(
            Path.Combine(_root, "summary", "档案", "2026", "11", "27"),
            Path.GetDirectoryName(paths.SummaryPath));
        Assert.Equal("2026-11-27_汇总.csv", Path.GetFileName(paths.SummaryPath));
        Assert.Equal("2026-11-27_1#工位汇总.csv", Path.GetFileName(paths.StationSummaryPath));
    }

    [Fact]
    public void Write_ConcurrentAppends_KeepOneHeaderAndEveryRow()
    {
        RightWiperProfileSection profile = CreateProfile();
        RightWiperCsvWriter writer = new();
        string root = Path.Combine(_root, "summary");

        Parallel.For(0, 8, index => writer.Write(CreateSnapshot(profile, $"SN-{index}"), profile, root, "tester"));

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
        string root = Path.Combine(_root, "summary");
        RightWiperCsvWriter writer = new();
        RightWiperCsvWriteResult first = writer.Write(CreateSnapshot(profile, "SN-OLD"), profile, root, "tester");

        // 模拟列顺序变化（表头不同）：旧汇总必须被轮转，而不是因文件仍被打开而失败。
        profile.NumericItemOrder =
        [
            nameof(RightWiperProfileSection.HeightDiff),
            nameof(RightWiperProfileSection.LoadSpeed),
        ];
        RightWiperCsvWriteResult second = writer.Write(CreateSnapshot(profile, "SN-NEW"), profile, root, "tester");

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

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(snapshot, profile, Path.Combine(_root, "summary"), string.Empty);

        Assert.Contains("configured-operator", File.ReadAllText(paths.SummaryPath));

        string summary = File.ReadAllText(paths.SummaryPath);
        Assert.Contains("N/A", summary);
        Assert.DoesNotContain("false", summary);
        Assert.DoesNotContain(",false,", summary);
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

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(
            snapshot, profile, Path.Combine(_root, "summary"), "tester");

        string[] lines = File.ReadAllLines(paths.SingleItemPath);
        Assert.Equal(13, lines.Length);
        Assert.Contains("测高", lines[5]);
        Assert.DoesNotContain("测高", lines[6]);

        string header = File.ReadAllText(paths.SummaryPath).Split("\r\n")[0];
        string[] columns = header.Split(',');
        Assert.Equal(30, columns.Length);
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

        RightWiperCsvWriteResult paths = new RightWiperCsvWriter().Write(
            snapshot, profile, Path.Combine(_root, "summary"), "tester");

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
