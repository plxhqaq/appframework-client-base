using AppFramework.Core.Internationalization;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// <see cref="CaseDirectoryScanner"/> 的识别与取数护栏（批量导出的入口）。
///
/// 为什么值得测：批量导出「一条明细」的定义完全由本扫描器给出。误判会导致
/// 「把 曲线数据 子目录当成新 case」「把上次导出结果重新扫进来」这类自我吞噬，
/// 而测试信息取错会让导出结果与源数据不一致（违反「时间/序列号必须来自被导入数据」）。
/// 这里逐条钉住：
///   · 老结构（详细数据 / 汇总 CSV）与新结构（曲线数据 等已知子目录 / 汇总 CSV）的认定；
///   · 汇总 CSV 优先于目录名与路径推导；
///   · 档案名以调用方提供的当前数据链档案名优先，路径仅作无名档案兜底；
///   · 路径中 yyyy/MM/dd 三级目录与 {N}#工位 目录的解析；
///   · excludedDirectory / bin / obj 的跳过，以及结果排序的确定性。
///
/// 全部在 <see cref="Path.GetTempPath"/> 下的临时树里跑，finally 清理。
/// </summary>
public sealed class CaseDirectoryScannerTests
{
    [Fact]
    public void Scan_LegacyTree_TakesSerialAndTimeFromSummaryCsv()
    {
        string root = NewTempRoot();
        try
        {
            string run = Path.Combine(root, "档案A", StationFolder(1), ResultFolder, "SN1");
            Directory.CreateDirectory(Path.Combine(run, DetailsFolder));
            File.WriteAllText(Path.Combine(run, DetailsFolder, "运行轮次_1.csv"), "0,0,0\n");
            WriteSummaryCsv(run, "2026-05-06 07:08:09.123", "SN1");

            CaseScanResult scan = CaseDirectoryScanner.Scan(root, CaseStorageLayout.Legacy);

            CaseRecord record = Assert.Single(scan.Cases);
            Assert.Equal("SN1", record.SerialNumber);
            Assert.Equal(new DateTime(2026, 5, 6, 7, 8, 9, 123), record.RecordTime);
            Assert.Equal(1, record.StationNumber);
            Assert.Equal("档案A", record.ArchiveName);
            Assert.True(record.HasTestInfoFromFile);
            Assert.Equal(Path.GetFullPath(run), Path.GetFullPath(record.CaseDirectory));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_ArchiveNameFromDataChain_WinsOverPathFolder()
    {
        // 档案名 = 当前数据链所在档案：老程序导出的源目录第一级常是 111 这类分组名，
        // 若截成档案名，工位截图上的「档案」下拉框与导出目录层级都会跟着写错
        string root = NewTempRoot();
        try
        {
            string run = Path.Combine(root, "111", StationFolder(3), ResultFolder, "SN1");
            Directory.CreateDirectory(Path.Combine(run, DetailsFolder));

            CaseRecord record = Assert.Single(
                CaseDirectoryScanner.Scan(root, CaseStorageLayout.Legacy, archiveFallback: "扭矩档案").Cases);

            Assert.Equal("扭矩档案", record.ArchiveName);
            // 工位仍从路径解析（只换档案名来源，不动工位口径）
            Assert.Equal(3, record.StationNumber);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_SummaryCsvSerialAndTime_WinOverDirectoryNameAndPathFolders()
    {
        string root = NewTempRoot();
        try
        {
            // 目录名是占位（SN9(1)）、路径里也没有日期目录：唯一可信来源是汇总 CSV
            string run = Path.Combine(root, "档案A", StationFolder(2), ResultFolder, "SN9(1)");
            Directory.CreateDirectory(Path.Combine(run, DetailsFolder));
            WriteSummaryCsv(run, "2026-01-02 03:04:05.678", "SN-from-csv");

            CaseRecord record = Assert.Single(
                CaseDirectoryScanner.Scan(root, CaseStorageLayout.Legacy).Cases);

            Assert.Equal("SN-from-csv", record.SerialNumber);
            Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, 678), record.RecordTime);
            Assert.Equal(2, record.StationNumber);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_LegacyTree_WithoutSummaryCsv_FallsBackToDirectoryName()
    {
        string root = NewTempRoot();
        try
        {
            string run = Path.Combine(root, "档案A", StationFolder(1), ResultFolder, "SN7");
            Directory.CreateDirectory(Path.Combine(run, DetailsFolder));

            CaseRecord record = Assert.Single(
                CaseDirectoryScanner.Scan(root, CaseStorageLayout.Legacy).Cases);

            Assert.Equal("SN7", record.SerialNumber);
            Assert.False(record.HasTestInfoFromFile);
            Assert.Equal("档案A", record.ArchiveName);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_CurrentTree_RecognizesRunDirectoryAndDerivesDateFromPath()
    {
        string root = NewTempRoot();
        try
        {
            string run = Path.Combine(root, "档案B", "2026", "11", "06", StationFolder(3), ResultFolder, "SN2");
            Directory.CreateDirectory(Path.Combine(run, CurveFolder));
            File.WriteAllText(Path.Combine(run, CurveFolder, "Total.csv"), "0,0\n1,10\n");

            CaseRecord record = Assert.Single(
                CaseDirectoryScanner.Scan(root, CaseStorageLayout.Current).Cases);

            Assert.Equal("SN2", record.SerialNumber);
            Assert.Equal(new DateTime(2026, 11, 6), record.RecordTime);
            Assert.Equal(3, record.StationNumber);
            Assert.Equal("档案B", record.ArchiveName);
            Assert.False(record.HasTestInfoFromFile);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_CurrentTree_RunDirectoryBySummaryCsvOnly()
    {
        // 新结构：只要目录里有 {SN}_汇总数据.csv 就认定为运行目录（哪怕数据子目录被删）
        string root = NewTempRoot();
        try
        {
            string run = Path.Combine(root, "档案B", StationFolder(1), ResultFolder, "SN3");
            Directory.CreateDirectory(run);
            WriteSummaryCsv(run, "2026-03-04 05:06:07.000", "SN3");

            CaseRecord record = Assert.Single(
                CaseDirectoryScanner.Scan(root, CaseStorageLayout.Current).Cases);

            Assert.Equal("SN3", record.SerialNumber);
            Assert.True(record.HasTestInfoFromFile);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_StopsDescendingOnceRunDirectoryIsFound()
    {
        // 命中运行目录即剪枝：其下的 曲线数据 不能被当成第二条 case
        string root = NewTempRoot();
        try
        {
            string run = Path.Combine(root, "档案B", StationFolder(1), ResultFolder, "SN2");
            Directory.CreateDirectory(Path.Combine(run, CurveFolder));
            File.WriteAllText(Path.Combine(run, CurveFolder, "Go.csv"), "0,0\n");

            CaseScanResult scan = CaseDirectoryScanner.Scan(root, CaseStorageLayout.Current);

            Assert.Single(scan.Cases);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_ExcludedDirectory_IsNotScanned()
    {
        // 目标导出根位于源根之内时，必须不把「本次导出的结果」重新扫进来
        string root = NewTempRoot();
        try
        {
            string sourceRun = Path.Combine(root, "源", "档案A", StationFolder(1), ResultFolder, "SN1");
            Directory.CreateDirectory(Path.Combine(sourceRun, DetailsFolder));

            string targetRun = Path.Combine(root, "导出结果", "档案A", StationFolder(1), ResultFolder, "SN-exported");
            Directory.CreateDirectory(Path.Combine(targetRun, DetailsFolder));

            CaseScanResult scan = CaseDirectoryScanner.Scan(
                root, CaseStorageLayout.Legacy, excludedDirectory: Path.Combine(root, "导出结果"));

            CaseRecord record = Assert.Single(scan.Cases);
            Assert.Equal("SN1", record.SerialNumber);
            Assert.Equal("源", record.ArchiveName);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_BinAndObjFolders_AreSkipped()
    {
        string root = NewTempRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "bin", "档案A", StationFolder(1), ResultFolder, "SNx", DetailsFolder));
            Directory.CreateDirectory(Path.Combine(root, "obj", "档案A", StationFolder(1), ResultFolder, "SNy", DetailsFolder));

            CaseScanResult scan = CaseDirectoryScanner.Scan(root, CaseStorageLayout.Legacy);

            Assert.Empty(scan.Cases);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_RootAtStationFolder_DoesNotTakeStationNameAsArchive()
    {
        // 源根选在工位目录（或更下层）时，相对路径第一级就是工位目录本身：
        // 那不是档案名，返回 null 由调用方用「当前数据链的档案名」兜底，
        // 否则面板上的「档案名称」会显示成工位名（3#工位）。
        string root = NewTempRoot();
        try
        {
            string stationRoot = Path.Combine(root, StationFolder(3));
            string run = Path.Combine(stationRoot, ResultFolder, "SN1");
            Directory.CreateDirectory(Path.Combine(run, DetailsFolder));

            CaseRecord record = Assert.Single(
                CaseDirectoryScanner.Scan(stationRoot, CaseStorageLayout.Legacy).Cases);

            Assert.Null(record.ArchiveName);
            Assert.Equal(3, record.StationNumber);
            Assert.Equal("SN1", record.SerialNumber);

            // 源根再选深一层（直接选中「测试结果」）：第一级变成了结构目录，同样不是档案名
            CaseRecord deeper = Assert.Single(
                CaseDirectoryScanner.Scan(Path.Combine(stationRoot, ResultFolder), CaseStorageLayout.Legacy).Cases);
            Assert.Null(deeper.ArchiveName);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_MissingOrEmptyRoot_ReturnsNoCasesWithoutThrowing()
    {
        string root = NewTempRoot();
        try
        {
            Assert.Empty(CaseDirectoryScanner.Scan(Path.Combine(root, "not-exists"), CaseStorageLayout.Legacy).Cases);

            Directory.CreateDirectory(root);
            Assert.Empty(CaseDirectoryScanner.Scan(root, CaseStorageLayout.Current).Cases);
            Assert.Empty(CaseDirectoryScanner.Scan(string.Empty, CaseStorageLayout.Current).Cases);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Scan_OrdersByRecordTimeThenSerial()
    {
        string root = NewTempRoot();
        try
        {
            string later = Path.Combine(root, "档案A", StationFolder(1), ResultFolder, "SN-B");
            Directory.CreateDirectory(Path.Combine(later, DetailsFolder));
            WriteSummaryCsv(later, "2026-05-06 12:00:00.000", "SN-B");

            string earlier = Path.Combine(root, "档案A", StationFolder(1), ResultFolder, "SN-A");
            Directory.CreateDirectory(Path.Combine(earlier, DetailsFolder));
            WriteSummaryCsv(earlier, "2026-05-06 08:00:00.000", "SN-A");

            IReadOnlyList<CaseRecord> cases = CaseDirectoryScanner.Scan(root, CaseStorageLayout.Legacy).Cases;

            Assert.Equal(["SN-A", "SN-B"], cases.Select(record => record.SerialNumber));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static string DetailsFolder => LanguageManager.Instance["TFW_DetailsFolder"];

    private static string CurveFolder => LanguageManager.Instance["TFW_CurveFolder"];

    private static string ResultFolder => LanguageManager.Instance["TFW_ResultFolder"];

    private static string StationFolder(int stationNumber) =>
        string.Format(LanguageManager.Instance["TFW_StationSuffix"], stationNumber);

    /// <summary>写一份只含表头 + 一条数据行的汇总 CSV（列序：完成时间, 产品序列号, 总等级, 总结果）</summary>
    private static void WriteSummaryCsv(string runDirectory, string time, string serial)
    {
        string suffix = LanguageManager.Instance["TFW_SummarySuffix"];
        File.WriteAllText(
            Path.Combine(runDirectory, $"{serial}{suffix}"),
            $"完成时间,产品序列号,测试总等级,测试总结果\n{time},{serial},A,OK\n");
    }

    private static string NewTempRoot() =>
        Path.Combine(Path.GetTempPath(), "case-scan-" + Guid.NewGuid().ToString("N"));

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响断言结论
        }
    }
}
