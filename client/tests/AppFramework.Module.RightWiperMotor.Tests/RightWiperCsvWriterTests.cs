using System.Text;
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
        Assert.Equal(16, singleLines.Length);
        Assert.StartsWith("StationID,StationName,SerialNumber", singleLines[1]);
        Assert.Contains("\"SN,001\"", singleLines[2]);
        Assert.Contains("TR155,SW-1,2026/11/27 08:00:01,PC-1,PASS", singleLines[2]);
        Assert.Equal(11, singleLines.Length - 5);
        Assert.Contains("边刷停位霍尔功能是否正常检测", singleLines[12]);
        Assert.Contains("true", singleLines[12]);

        string summary = File.ReadAllText(paths.SummaryPath);
        Assert.Equal(39, summary[..summary.IndexOf("\r\n", StringComparison.Ordinal)].Split(',').Length);
        Assert.Contains("true/false", summary);
        Assert.Contains("[-10:10]", summary);
        Assert.DoesNotContain("N/A", summary);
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

    private static RightWiperTestSnapshot CreateSnapshot(RightWiperProfileSection profile, string serialNumber)
    {
        DateTime now = new(2026, 11, 27, 8, 0, 0);
        RightWiperNumericTestResult[] numeric = profile.GetNumericItems()
            .Select(item => item.Judge(double.Parse(item.RangeText[1..].Split(';')[0].Split(',')[0], System.Globalization.CultureInfo.InvariantCulture)))
            .ToArray();
        return RightWiperTestSnapshot.Empty(1, "工位1", "档案", now) with
        {
            SerialNumber = serialNumber,
            StartedAt = now,
            FinishedAt = now.AddSeconds(1.234),
            Completed = true,
            OverallOk = true,
            NumericResults = numeric,
            RotationDirectionPassed = true,
            TakebackHallPassed = true,
        };
    }
}
