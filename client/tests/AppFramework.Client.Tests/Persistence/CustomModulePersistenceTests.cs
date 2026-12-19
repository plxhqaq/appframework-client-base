using System.IO.Compression;
using System.Text;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Service;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.History;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Module;
using AppFramework.Service;
using AppFramework.Service.Persistence;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// 模块自定义存盘/导出内容能力护栏：单值 OK/NG 模块（内阻/绝缘/电容）用简化 CSV 完全替代
/// 框架通用模板（不再产生 X/Y/等级/滚动汇总等冗余文件），框架保留目录分配与路径安全校验。
/// </summary>
public sealed class CustomModulePersistenceTests
{
    private static readonly DateTime RecordTime = new(2026, 12, 18, 9, 30, 0, 123, DateTimeKind.Local);

    [Fact]
    public void SimpleResultCsv_WritesOnlySingleValueColumnsAndEscapesFields()
    {
        TestItemResult[] items =
        [
            new TestItemResult
            {
                ItemName = "电阻",
                Value = 1.234,
                Unit = "Ω",
                MinValue = 1,
                MaxValue = 2,
                IsOk = true,
                IsJudged = true,
            },
            new TestItemResult
            {
                ItemName = "绝缘,电阻",
                Value = 3.5,
                Unit = "MΩ",
                IsOk = false,
                IsJudged = false,
            },
        ];

        byte[] bytes = SimpleResultCsv.Build("档案,甲", "SN\"1", "2#工位", RecordTime, items, overallOk: false);
        string text = Encoding.UTF8.GetString(bytes);
        string[] lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);
        Assert.Equal(
            WriterHelpers.ParseCsvLine(lines[0]),
            ["测试时间", "产品序列号", "工位", "档案", "测试项目", "实测值", "单位", "下限", "上限", "结果", "测试总结果"]);
        Assert.DoesNotContain("X", lines[0]);
        Assert.DoesNotContain("Y", lines[0]);
        Assert.DoesNotContain("等级", lines[0]);

        List<string> first = WriterHelpers.ParseCsvLine(lines[1]);
        Assert.Equal(
            ["2026-12-18 09:30:00.123", "SN\"1", "2#工位", "档案,甲", "电阻", "1.234", "Ω", "1", "2", "OK", "NG"],
            first);

        List<string> second = WriterHelpers.ParseCsvLine(lines[2]);
        Assert.Equal("绝缘,电阻", second[4]);
        Assert.Equal(string.Empty, second[7]);
        Assert.Equal(string.Empty, second[8]);
        Assert.Equal("N/A", second[9]);
    }

    [Fact]
    public void PersistRunFiles_CustomSaveReplacesDefaultTemplateAndAllowsNestedPaths()
    {
        string root = NewTempRoot();
        try
        {
            bool providerCalled = false;
            ModulePersistenceInfo moduleInfo = new(
                PersistenceContentKind.All,
                [new(PersistenceContentKind.All, _ =>
                {
                    providerCalled = true;
                    return [("不应该写入.txt", [9])];
                })],
                ExportFileGenerator: null,
                SaveFileGenerator: _ => [("测试结果.csv", [1, 2, 3]), ("子目录/附加.txt", [4, 5])]);

            string runDirectory = Persist(root, moduleInfo, "SN-CUSTOM", payload => { });

            Assert.False(providerCalled);
            Assert.Equal(
                new[] { "测试结果.csv", "附加.txt" },
                Directory.GetFiles(runDirectory, "*", SearchOption.AllDirectories)
                    .Select(Path.GetFileName)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray());
            Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(runDirectory, "测试结果.csv")));
            Assert.Equal([4, 5], File.ReadAllBytes(Path.Combine(runDirectory, "子目录", "附加.txt")));

            string relative = Path.GetRelativePath(root, runDirectory);
            string[] segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(["档案甲", "2026", "12", "18", "3#工位", "测试结果", "SN-CUSTOM"], segments);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void PersistRunFiles_CustomEmptyListSuppressesDefaultTemplate()
    {
        string root = NewTempRoot();
        try
        {
            ModulePersistenceInfo moduleInfo = new(
                PersistenceContentKind.All,
                [],
                ExportFileGenerator: null,
                SaveFileGenerator: _ => []);

            string runDirectory = Persist(root, moduleInfo, "SN-EMPTY", payload => { });

            Assert.Empty(Directory.GetFiles(runDirectory, "*", SearchOption.AllDirectories));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void PersistRunFiles_NullCustomSaveFallsBackToDefaultTemplate()
    {
        string root = NewTempRoot();
        try
        {
            ModulePersistenceInfo moduleInfo = new(
                PersistenceContentKind.All,
                [],
                ExportFileGenerator: null,
                SaveFileGenerator: _ => null);

            string runDirectory = Persist(root, moduleInfo, "SN-DEFAULT", payload => { });

            string[] files = Directory.GetFiles(runDirectory, "*", SearchOption.AllDirectories);
            Assert.True(files.Length > 1, "默认存盘模板应生成多个文件");
            Assert.DoesNotContain(files, file => Path.GetFileName(file) == "测试结果.csv");
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void WriteModuleContent_RejectsPathTraversal()
    {
        string root = NewTempRoot();
        try
        {
            string runDirectory = Path.Combine(root, "run");
            Directory.CreateDirectory(runDirectory);

            Assert.Throws<InvalidOperationException>(() =>
                TestDataFileWriter.WriteModuleContent(runDirectory, [("../越界.txt", [1])]));
            Assert.False(File.Exists(Path.Combine(root, "越界.txt")));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void ModuleRecordFileExporter_CustomExportWritesOnlyModuleFilesAndSkipsTraversal()
    {
        string tempRoot = NewTempRoot();
        try
        {
            HistoryRecord record = NewRecord("InternalResistance");
            PersistencePayload payload = NewPayload();
            ModulePersistenceInfo moduleInfo = new(
                PersistenceContentKind.All,
                [],
                ExportFileGenerator: ctx => [("测试结果.csv", SimpleResultCsv.Build(
                    ctx.ArchiveName, ctx.SerialNumber, ctx.StationNumber, ctx.RecordTime,
                    ctx.Payload?.ItemResults, payload.OverallOk))]);

            ModuleRecordFileExporter.WriteRecord(tempRoot, record, record.ModuleId, moduleInfo, payload, null, null);

            string exported = Assert.Single(Directory.GetFiles(tempRoot, "测试结果.csv", SearchOption.AllDirectories));
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(exported));
            Assert.Contains("电阻", text);
            Assert.Equal(1, Directory.GetFiles(tempRoot, "*", SearchOption.AllDirectories).Length);

            string tempRoot2 = NewTempRoot();
            try
            {
                ModulePersistenceInfo traversal = new(
                    PersistenceContentKind.All,
                    [],
                    ExportFileGenerator: _ => [("ok.txt", [1]), ("../escape.txt", [2])]);
                ModuleRecordFileExporter.WriteRecord(tempRoot2, record, record.ModuleId, traversal, payload, null, null);
                Assert.Single(Directory.GetFiles(tempRoot2, "ok.txt", SearchOption.AllDirectories));
                Assert.False(File.Exists(Path.Combine(tempRoot2, "escape.txt")));
            }
            finally
            {
                DeleteQuietly(tempRoot2);
            }
        }
        finally
        {
            DeleteQuietly(tempRoot);
        }
    }

    [Fact]
    public void PersistRunFiles_SummaryGeneratorAppendsFourLevelSummaryCsvs()
    {
        string root = NewTempRoot();
        try
        {
            ModulePersistenceInfo moduleInfo = new(
                PersistenceContentKind.All,
                [],
                ExportFileGenerator: null,
                SaveFileGenerator: _ => [],
                SummaryFileGenerator: CreateSummaryFiles);

            Persist(root, moduleInfo, "SN-A", _ => { });
            Persist(root, moduleInfo, "SN-B", _ => { });

            string archiveRoot = Path.Combine(root, "档案甲");
            string dailyPath = Path.Combine(archiveRoot, "汇总", "按日期", "2026-12-18", "3#工位_日汇总.csv");
            string dailyAllPath = Path.Combine(archiveRoot, "汇总", "按日期", "2026-12-18", "2026-12-18_总汇总.csv");
            string stationAllPath = Path.Combine(archiveRoot, "汇总", "总汇总", "3#工位_总汇总.csv");
            string archiveAllPath = Path.Combine(archiveRoot, "汇总", "总汇总", "档案甲_总汇总.csv");
            foreach (string path in new[] { dailyPath, dailyAllPath, stationAllPath, archiveAllPath })
            {
                Assert.True(File.Exists(path), $"缺少汇总文件：{path}");
                string[] lines = File.ReadAllLines(path);
                Assert.Equal(3, lines.Length);
                Assert.Contains("产品序列号", lines[0]);
                Assert.Contains("电阻_实测值", lines[0]);
                Assert.Contains("SN-A", lines[1]);
                Assert.Contains("SN-B", lines[2]);
            }
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task HistoryRecordPackageExporter_UsesModuleCustomExportFiles()
    {
        string root = NewTempRoot();
        try
        {
            Directory.CreateDirectory(root);
            HistoryRecord record = NewRecord("InternalResistance");
            PersistencePayload payload = NewPayload();
            (string json, int version) = PersistencePayloadCodec.Serialize(payload);
            FakeHistoryRecordService service = new(record, new HistoryRecordData
            {
                HistoryRecordId = record.HistoryRecordId,
                PayloadJson = json,
                PayloadVersion = version,
            });

            ModulePersistenceInfo moduleInfo = new(
                PersistenceContentKind.All,
                [],
                ExportFileGenerator: ctx => [("测试结果.csv", SimpleResultCsv.Build(
                    ctx.ArchiveName, ctx.SerialNumber, ctx.StationNumber, ctx.RecordTime,
                    ctx.Payload?.ItemResults, payload.OverallOk))],
                SummaryFileGenerator: CreateSummaryFiles);

            string zipPath = Path.Combine(root, "export.zip");
            await HistoryRecordPackageExporter.ExportZipAsync(
                service, [record], zipPath, modulePersistenceResolver: moduleId =>
                    string.Equals(moduleId, record.ModuleId, StringComparison.OrdinalIgnoreCase) ? moduleInfo : null);

            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            Assert.Contains(archive.Entries, entry => entry.FullName.EndsWith("/测试结果.csv", StringComparison.Ordinal));
            Assert.Contains(archive.Entries, entry => entry.FullName.Replace('\\', '/').EndsWith("档案甲/汇总/总汇总/档案甲_总汇总.csv", StringComparison.Ordinal));
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    private static string Persist(
        string root,
        ModulePersistenceInfo moduleInfo,
        string serial,
        Action<PersistencePayload> configure)
    {
        PersistencePayload payload = NewPayload();
        configure(payload);
        TestResultPersistenceContext context = new()
        {
            StationNumber = 3,
            SerialNumber = serial,
            ArchiveName = "档案甲",
            FinishedAt = RecordTime,
            ModuleId = "InternalResistance",
            ExecutionResult = new GraphExecutionResult { OverallOk = payload.OverallOk, ItemResults = payload.ItemResults },
        };
        TestRunFileContext fileContext = new()
        {
            RootPath = root,
            ArchiveName = "档案甲",
            StationNumber = 3,
            SerialNumber = serial,
            RecordTime = RecordTime,
            WriteRollingSummaries = true,
        };

        return TestResultPersistenceService.PersistRunFiles(fileContext, context, payload, RecordTime, moduleInfo);
    }

    private static PersistencePayload NewPayload() => new()
    {
        SavedAt = RecordTime,
        OverallOk = true,
        ItemResults =
        [
            new TestItemResult
            {
                ItemName = "电阻",
                Value = 1.25,
                Unit = "Ω",
                MinValue = 1,
                MaxValue = 2,
                IsOk = true,
                IsJudged = true,
                ShouldPersist = true,
            },
        ],
    };

    private static HistoryRecord NewRecord(string moduleId) => new()
    {
        HistoryRecordId = Guid.NewGuid(),
        SerialNumber = "SN-ZIP",
        ArchiveName = "档案甲",
        WorkStationNumber = "3#工位",
        RecordTime = RecordTime,
        ModuleId = moduleId,
    };

    private static IReadOnlyList<(string RelativePath, byte[] Content)> CreateSummaryFiles(
        ModuleSummaryGenerationContext context)
    {
        ModuleSummaryContext moduleContext = new(
            context.RootPath,
            [.. context.Records.Select(record => new AppFramework.Module.ModuleSummaryRecord(
                record.ArchiveName,
                record.SerialNumber,
                record.StationNumber,
                record.RecordTime,
                record.Payload,
                record.OverallOk))],
            context.AppendExisting);
        return [.. SimpleSummaryCsv.CreateSummaryFiles(moduleContext).Select(file => (file.RelativePath, file.Content))];
    }

    private static string NewTempRoot() => Path.Combine(
        Path.GetTempPath(), "appfw-custom-persistence", Guid.NewGuid().ToString("N"));

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class FakeHistoryRecordService(HistoryRecord record, HistoryRecordData data) : IHistoryRecordService
    {
        public Task<ServiceOperateResult<List<Guid>>> GetHistoryRecordDataIdsAsync(IReadOnlyCollection<Guid> ids) =>
            Task.FromResult(ServiceOperateResult<List<Guid>>.Success([.. ids.Where(id => id == record.HistoryRecordId)]));

        public Task<ServiceOperateResult<HistoryRecordData?>> GetHistoryRecordDataAsync(Guid historyRecordId) =>
            Task.FromResult(ServiceOperateResult<HistoryRecordData?>.Success(
                historyRecordId == record.HistoryRecordId ? data : null));

        public Task<ServiceOperateResult<PaginatedList<HistoryRecord>>> QueryPagedHistoryRecordsAsync(int current, int pageSize, string? serialNumber, ResultType? result, string? workStationNumber, string? archiveName, string? resultLevel, DateTime? startTime, DateTime? endTime, string? moduleId = null, string? operatorName = null) => throw new NotImplementedException();
        public Task<ServiceOperateResult<List<HistoryRecord>>> QueryHistoryRecordsAsync(string? serialNumber, ResultType? result, string? workStationNumber, string? archiveName, string? resultLevel, DateTime? startTime, DateTime? endTime, string? moduleId = null, string? operatorName = null) => throw new NotImplementedException();
        public ServiceOperateResult<int> InsertHistoryRecords(List<HistoryRecord> historyRecords) => throw new NotImplementedException();
        public Task<ServiceOperateResult<int>> InsertHistoryRecordWithDataAsync(HistoryRecord record, HistoryRecordData data) => throw new NotImplementedException();
        public Task<ServiceOperateResult<HistoryRecordCountInfo>> CountByFilterAsync(DateTime? before, ResultType? result, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ServiceOperateResult<List<Guid>>> QueryIdsByFilterAsync(DateTime? before, ResultType? result, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ServiceOperateResult<int>> DeleteByFilterAsync(DateTime before, ResultType? result, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ServiceOperateResult<RetestWindowSnapshot>> GetRetestWindowSnapshotAsync(string serialNumber, string moduleId, DateTime since, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> GetDistinctModuleIdsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> GetDistinctOperatorNamesAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }
}
