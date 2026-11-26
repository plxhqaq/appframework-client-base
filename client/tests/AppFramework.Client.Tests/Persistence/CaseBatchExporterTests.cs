using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Persistence;
using AppFramework.Data.Processing.Tools.Statistics;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// <see cref="CaseBatchExporter"/> 的编排护栏（批量导出的核心）。
///
/// 为什么值得测：这里是「一条明细」从源数据到落盘的唯一通路，也是需求 4/5 的落点 ——
///   · 需求 5：没有总曲线/读不了 → 自动跳过并标记原因；段数不符 → 失败并给出实际段数；
///   · 需求 4：落盘里的序列号与完成时间必须来自被导入的那条数据，不能被 DateTime.Now 顶替；
///   · 失败分级：源数据不满足条件算 Skipped，可诊断的加工错误算 Failed，取消算 Cancelled；
///   · 取消：预取消的 token 不能让异常逃逸，必须逐条标记 Cancelled 且 Summary.Cancelled=true；
///   · 图像是副产物：无渲染器时只提示一次，不改变条目状态。
///
/// 刻意不引用任何渲染工程（渲染工程有独立的测试工程），用 null 渲染器即可覆盖编排逻辑。
/// 全部在临时目录里跑，finally 清理。
/// </summary>
public sealed class CaseBatchExporterTests
{
    /// <summary>去程 4 点 + 回程 3 点：X 先增后减 → 恰好 2 段</summary>
    private static readonly double[] RoundTripX = [0, 1, 2, 3, 2, 1, 0];
    private static readonly double[] RoundTripY = [0, 10, 20, 30, 25, 15, 5];

    [Fact]
    public async Task RunDirectoryAsync_MissingTotalCurve_IsSkippedWithReason()
    {
        string root = NewTempRoot();
        try
        {
            string caseDirectory = Path.Combine(root, "src", "SN-missing");
            Directory.CreateDirectory(caseDirectory);

            CaseBatchSummary summary = await RunAsync(
                root,
                [Record(caseDirectory, "SN-missing")],
                options: Options(root, renderImages: false));

            CaseBatchItemResult item = Assert.Single(summary.Items);
            Assert.Equal(CaseBatchItemStatus.Skipped, item.Status);
            Assert.False(string.IsNullOrWhiteSpace(item.Error));
            Assert.Null(item.OutputDirectory);
            Assert.Equal(0, summary.SucceededCount);
            Assert.Null(summary.FatalError);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_TotalCurveWithSinglePoint_IsSkipped()
    {
        // 单点曲线无法切段：CurveFileIO 读得到（Count=1），但编排器按「点数不足」跳过
        string root = NewTempRoot();
        try
        {
            string caseDirectory = Path.Combine(root, "src", "SN-one-point");
            Directory.CreateDirectory(caseDirectory);
            File.WriteAllText(Path.Combine(caseDirectory, "Total.csv"), "0,5\n");

            CaseBatchSummary summary = await RunAsync(
                root,
                [Record(caseDirectory, "SN-one-point")],
                options: Options(root, renderImages: false));

            CaseBatchItemResult item = Assert.Single(summary.Items);
            Assert.Equal(CaseBatchItemStatus.Skipped, item.Status);
            Assert.False(string.IsNullOrWhiteSpace(item.Error));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_SegmentCountMismatch_IsFailed()
    {
        // 只增不返的总曲线（4 点全程单调）切出 1 段，适配器要求 2 段 → 可诊断的错误 → Failed
        string root = NewTempRoot();
        try
        {
            string caseDirectory = Path.Combine(root, "src", "SN-monotonic");
            Directory.CreateDirectory(caseDirectory);
            WriteCurve(Path.Combine(caseDirectory, "Total.csv"), [0, 1, 2, 3], [0, 10, 20, 30]);

            CaseBatchSummary summary = await RunAsync(
                root,
                [Record(caseDirectory, "SN-monotonic")],
                options: Options(root, renderImages: false));

            CaseBatchItemResult item = Assert.Single(summary.Items);
            Assert.Equal(CaseBatchItemStatus.Failed, item.Status);
            Assert.Contains("2", item.Error!, StringComparison.Ordinal);
            Assert.Equal(0, summary.SkippedCount);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_PartialNodeFailure_StillSucceedsWithWarning()
    {
        // 一个测试项的区间选空了（本产品曲线里没有这个区间的点）+ 一个能算出来的测试项。
        // 与预览页同一口径：结果照常导出，只在该条上记一条警告——否则一条档案里某个区间写错，
        // 整批几百条全变 Failed（现场就遇到过：03 档案的 Z4 区间选空，316 条全失败）。
        string root = NewTempRoot();
        try
        {
            string caseDirectory = Path.Combine(root, "src", "SN-partial");
            Directory.CreateDirectory(caseDirectory);
            WriteCurve(Path.Combine(caseDirectory, "Total.csv"), RoundTripX, RoundTripY);

            CaseBatchSummary summary = await RunWithGraphAsync(
                CreateMixedResultGraph(includeHealthyItem: true),
                [Record(caseDirectory, "SN-partial")],
                Options(root, renderImages: false));

            CaseBatchItemResult item = Assert.Single(summary.Items);
            Assert.Equal(CaseBatchItemStatus.Succeeded, item.Status);
            Assert.NotNull(item.OutputDirectory);
            Assert.Equal(0, summary.FailedCount);

            // 警告里必须带出是哪一项没算出来（行内可见，不用去翻日志）
            Assert.NotNull(item.Warnings);
            Assert.Contains(item.Warnings!, warning => warning.Contains("空区间项", StringComparison.Ordinal));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_AllTestItemsFailed_IsFailed()
    {
        // 一个测试项都没算出来：图与这份数据根本不匹配，写出去只剩空壳 → 判失败（不能报成功）
        string root = NewTempRoot();
        try
        {
            string caseDirectory = Path.Combine(root, "src", "SN-empty");
            Directory.CreateDirectory(caseDirectory);
            WriteCurve(Path.Combine(caseDirectory, "Total.csv"), RoundTripX, RoundTripY);

            CaseBatchSummary summary = await RunWithGraphAsync(
                CreateMixedResultGraph(includeHealthyItem: false),
                [Record(caseDirectory, "SN-empty")],
                Options(root, renderImages: false));

            CaseBatchItemResult item = Assert.Single(summary.Items);
            Assert.Equal(CaseBatchItemStatus.Failed, item.Status);
            Assert.Contains("空区间项", item.Error!, StringComparison.Ordinal);
            Assert.Equal(1, summary.FailedCount);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_Success_WritesCurrentLayoutWithImportedTestInfo()
    {
        string root = NewTempRoot();
        try
        {
            DateTime recordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);
            string caseDirectory = Path.Combine(root, "src", "SN-OK");
            Directory.CreateDirectory(caseDirectory);
            WriteCurve(Path.Combine(caseDirectory, "Total.csv"), RoundTripX, RoundTripY);

            CaseBatchSummary summary = await RunAsync(
                root,
                [Record(caseDirectory, "SN-OK", recordTime, stationNumber: 2, archiveName: "档案X")],
                options: Options(root, renderImages: false));

            CaseBatchItemResult item = Assert.Single(summary.Items);
            Assert.Equal(CaseBatchItemStatus.Succeeded, item.Status);
            Assert.Null(item.Error);

            string output = item.OutputDirectory!;
            Assert.True(Directory.Exists(output), $"缺少输出目录 {output}");

            // 新结构：曲线落在 曲线数据\{SourceName}.csv（SourceName 取上游节点名）
            string goCurve = Path.Combine(output, CurveFolder, "Go.csv");
            Assert.True(File.Exists(goCurve), $"缺少 {goCurve}");
            List<string> curveLines = [.. File.ReadAllLines(goCurve)];
            Assert.Equal(["Time", "X", "Y"], WriterHelpers.ParseCsvLine(curveLines[0]));
            Assert.Equal(4 + 1, curveLines.Count); // Go 段 4 点（(0,4) 段）+ 表头

            // 需求 4 护栏：汇总 CSV 的序列号与完成时间等于被导入的那条数据
            string summaryCsv = Path.Combine(output, $"SN-OK{SummarySuffix}");
            Assert.True(File.Exists(summaryCsv), $"缺少 {summaryCsv}");
            List<string> row = WriterHelpers.ParseCsvLine(File.ReadAllLines(summaryCsv)[1]);
            Assert.Equal("2026-05-06 07:08:09.123", row[0]);
            Assert.Equal("SN-OK", row[1]);

            // 输出目录层级里带工位与档案（来自被导入数据）
            string relative = Path.GetRelativePath(root, output);
            Assert.Contains("档案X", relative, StringComparison.Ordinal);
            Assert.Contains(StationFolder(2), relative, StringComparison.Ordinal);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_PreCancelledToken_MarksEveryCaseCancelled()
    {
        string root = NewTempRoot();
        try
        {
            (string first, string second) = CreateTwoValidCases(root);

            using CancellationTokenSource cts = new();
            await cts.CancelAsync();

            CaseBatchExporter exporter = CreateExporter();
            CaseBatchSummary summary = await exporter.RunDirectoryAsync(
                new CaseScanResult([Record(first, "SN-A"), Record(second, "SN-B")], []),
                Options(root, renderImages: false),
                progress: null,
                token: cts.Token);

            Assert.True(summary.Cancelled);
            Assert.Equal(2, summary.CancelledCount);
            Assert.Equal(0, summary.SucceededCount);
            Assert.Null(summary.FatalError);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_ReportsOneProgressPerCase()
    {
        string root = NewTempRoot();
        try
        {
            (string first, string second) = CreateTwoValidCases(root);
            CollectingProgress progress = new();

            CaseBatchSummary summary = await RunAsync(
                root,
                [Record(first, "SN-A"), Record(second, "SN-B")],
                options: Options(root, renderImages: false),
                progress: progress);

            Assert.Equal(2, summary.SucceededCount);
            Assert.Equal(2, progress.Reports.Count);
            Assert.Equal([1, 2], progress.Reports.Select(report => report.Completed));
            Assert.All(progress.Reports, report => Assert.Equal(2, report.Total));
            Assert.Equal("SN-B", progress.Reports[^1].CurrentSerial);
            Assert.All(progress.Reports, report => Assert.NotNull(report.LastItem));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_ReportsSegmentedTiming()
    {
        // 分段耗时是后续性能优化的度量门禁：必须真有值，且各段互不重叠（分段合计 ≤ 总计），
        // 否则「优化后执行/面板阶段降了多少」就无从判读
        string root = NewTempRoot();
        try
        {
            (string first, string second) = CreateTwoValidCases(root);

            CaseBatchSummary summary = await RunAsync(
                root,
                [Record(first, "SN-A"), Record(second, "SN-B")],
                options: Options(root, renderImages: false));

            Assert.Equal(2, summary.SucceededCount);
            CaseBatchTiming timing = Assert.IsType<CaseBatchTiming>(summary.Timing);
            Assert.True(timing.TotalMs >= 0);
            Assert.True(timing.ReadMs >= 0);
            Assert.True(timing.ExecuteMs >= 0);
            Assert.True(timing.WriteMs >= 0);

            long parts = timing.ReadMs + timing.ExecuteMs
                + timing.RenderChartMs + timing.RenderPanelMs + timing.WriteMs;
            Assert.True(parts <= timing.TotalMs, $"分段合计 {parts} ms 超过总计 {timing.TotalMs} ms（分段有重叠）");
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_WithoutImageRenderer_SucceedsAndWarnsOnlyOnce()
    {
        // 图像是副产物：没接渲染器不能影响测试数据落盘，也不能逐条刷屏
        string root = NewTempRoot();
        try
        {
            (string first, string second) = CreateTwoValidCases(root);

            CaseBatchSummary summary = await RunAsync(
                root,
                [Record(first, "SN-A"), Record(second, "SN-B")],
                options: Options(root, renderImages: true));

            Assert.Equal(2, summary.SucceededCount);
            CaseBatchItemResult[] items = [.. summary.Items];
            Assert.Single(items[0].Warnings!);
            Assert.Null(items[1].Warnings);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunMemoryAsync_MergesTotalFromSegments_AndWritesLayout()
    {
        // 内存源（需求「两者都要」的第二路）：Total 由适配器拼回补齐，
        // requiredSourceKeys 含 Total → 能成功即证明补齐生效（否则会因缺数据源失败）
        string root = NewTempRoot();
        try
        {
            string caseDirectory = Path.Combine(root, "memory");
            Directory.CreateDirectory(caseDirectory);

            Dictionary<string, CurveData> inputs = new(StringComparer.Ordinal)
            {
                ["Go"] = new CurveData([0, 1, 2, 3], [0, 10, 20, 30]),
                ["Back"] = new CurveData([2, 1, 0], [25, 15, 5]),
            };

            CaseBatchExporter exporter = CreateExporter();
            CaseBatchSummary summary = await exporter.RunMemoryAsync(
                inputs,
                Record(caseDirectory, "SN-MEMO", new DateTime(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local)),
                Options(root, renderImages: false),
                progress: null,
                token: CancellationToken.None);

            CaseBatchItemResult item = Assert.Single(summary.Items);
            Assert.Equal(CaseBatchItemStatus.Succeeded, item.Status);
            Assert.True(File.Exists(Path.Combine(item.OutputDirectory!, CurveFolder, "Go.csv")));
            // 输入未被就地修改（编排器内部拷贝后再补 Total）
            Assert.False(inputs.ContainsKey("Total"));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_FixedChartRange_IsHandedToRenderer()
    {
        // 批量导出勾了「固定图表显示范围」：渲染器收到的规格必须是用户填的矩形，
        // 且 AutoScaleRange 关闭——只改边界不关自动缩放等于没改（后端仍会按数据重算）。
        string root = NewTempRoot();
        try
        {
            (string first, _) = CreateTwoValidCases(root);
            CapturingImageRenderer renderer = new();
            CaseBatchExporter exporter = CreateExporter(renderer, new FakeChartSpecProvider());

            CaseBatchSummary summary = await exporter.RunDirectoryAsync(
                new CaseScanResult([Record(first, "SN-A")], []),
                Options(
                    root,
                    renderImages: true,
                    chartRange: new CaseChartRange(CaseChartRangeMode.Fixed, 0d, 90d, -50d, 60d)),
                progress: null,
                token: CancellationToken.None);

            Assert.Equal(CaseBatchItemStatus.Succeeded, Assert.Single(summary.Items).Status);

            CaseChartSpec spec = Assert.Single(renderer.Requests).ChartSpec!;
            Assert.Equal(0d, spec.XMin);
            Assert.Equal(90d, spec.XMax);
            Assert.Equal(-50d, spec.YMin);
            Assert.Equal(60d, spec.YMax);
            Assert.False(spec.AutoScaleRange);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public async Task RunDirectoryAsync_WithoutChartRange_KeepsDeclaredAutoScale()
    {
        // 默认（自动缩放）：模块声明的规格原样下传，范围不被覆写
        string root = NewTempRoot();
        try
        {
            (string first, _) = CreateTwoValidCases(root);
            CapturingImageRenderer renderer = new();
            CaseBatchExporter exporter = CreateExporter(renderer, new FakeChartSpecProvider());

            CaseBatchSummary summary = await exporter.RunDirectoryAsync(
                new CaseScanResult([Record(first, "SN-A")], []),
                Options(root, renderImages: true),
                progress: null,
                token: CancellationToken.None);

            Assert.Equal(CaseBatchItemStatus.Succeeded, Assert.Single(summary.Items).Status);

            CaseChartSpec spec = Assert.Single(renderer.Requests).ChartSpec!;
            Assert.True(spec.AutoScaleRange);
            Assert.Equal(-5d, spec.XMin);
            Assert.Equal(180d, spec.XMax);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    /// <summary>只记下请求的渲染器（图像是副产物，返回空结果即可，便于断言下传的图表规格）</summary>
    private sealed class CapturingImageRenderer : ICaseImageRenderer
    {
        public List<CaseImageRequest> Requests { get; } = [];

        public CaseImages Render(CaseImageRequest request, CancellationToken token)
        {
            Requests.Add(request);
            return CaseImages.Empty;
        }
    }

    /// <summary>模仿模块声明：老程序 InitChart 的兜底范围 + 自动缩放</summary>
    private sealed class FakeChartSpecProvider : ICaseChartSpecProvider
    {
        public CaseChartSpec GetChartSpec(CaseChartRenderContext context) => new(
            Title: "图表",
            XTitle: "角度",
            YTitle: "扭矩",
            XMin: -5d,
            XMax: 180d,
            YMin: -150d,
            YMax: 150d,
            AutoScaleRange: true);
    }

    /// <summary>同步收集进度回调（不用 Progress&lt;T&gt;：它依赖同步上下文，测试里会丢回调）</summary>
    private sealed class CollectingProgress : IProgress<CaseBatchProgress>
    {
        public List<CaseBatchProgress> Reports { get; } = [];

        public void Report(CaseBatchProgress value) => Reports.Add(value);
    }

    private static string CurveFolder => LanguageManager.Instance["TFW_CurveFolder"];

    private static string SummarySuffix => LanguageManager.Instance["TFW_SummarySuffix"];

    private static string StationFolder(int stationNumber) =>
        string.Format(LanguageManager.Instance["TFW_StationSuffix"], stationNumber);

    /// <summary>
    /// 源（Go）→ 曲线持久化。这是「导出一条明细」最小的合法图：
    /// 数据源产出曲线，持久化节点把它变成 PersistenceEntry（SourceName 取上游节点名 = Go）。
    /// </summary>
    /// <param name="imageRenderer">可选的图像渲染器（null = 无渲染器，图像只提示一次）</param>
    /// <param name="chartSpecProvider">可选的图表规格提供者（null = 模块不提供图表）</param>
    private static CaseBatchExporter CreateExporter(
        ICaseImageRenderer? imageRenderer = null,
        ICaseChartSpecProvider? chartSpecProvider = null)
    {
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode
        {
            Id = "src",
            Kind = NodeKind.Source,
            Name = "Go",
            InputKey = "Go"
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = "sink",
            Kind = NodeKind.Persistence,
            Name = "Go",
            ToolId = "Persist.CurveSink",
            InputIds = ["src"]
        });

        DataProcessingToolRegistry registry = new();
        registry.Register(new CurvePersistenceTool());

        return new CaseBatchExporter(
            new ProcessingGraphEngine(registry),
            graph,
            new FakeCaseCurveAdapter(expectedSegmentCount: 2),
            renderSources: chartSpecProvider is null ? null : new CaseRenderSources(chartSpecProvider, null),
            imageRenderer: imageRenderer,
            // Total 也要：适配器切段时必须同时给出 Total（引用 Total 数据源的链条同样要能跑）
            requiredSourceKeys: ["Go", "Total"]);
    }

    /// <summary>
    /// Go → 区间统计（区间内无点，必然失败）→ Output「空区间项」；
    /// 可选再挂一条能算出来的「正常项」；Go 另接曲线持久化（保证有东西可写盘）。
    /// </summary>
    /// <param name="includeHealthyItem">是否加上能算出来的那个测试项</param>
    private static ProcessingGraphDefinition CreateMixedResultGraph(bool includeHealthyItem)
    {
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode { Id = "src", Kind = NodeKind.Source, Name = "Go", InputKey = "Go" });
        graph.Nodes.Add(StatisticNode("badStat", "空区间统计", "[50,60]"));
        graph.Nodes.Add(new GraphNode
        {
            Id = "badOut",
            Kind = NodeKind.Output,
            Name = "空区间项",
            InputIds = ["badStat"]
        });

        if (includeHealthyItem)
        {
            graph.Nodes.Add(StatisticNode("okStat", "正常区间统计", "[0,5]"));
            graph.Nodes.Add(new GraphNode
            {
                Id = "okOut",
                Kind = NodeKind.Output,
                Name = "正常项",
                InputIds = ["okStat"]
            });
        }

        graph.Nodes.Add(new GraphNode
        {
            Id = "sink",
            Kind = NodeKind.Persistence,
            Name = "Go",
            ToolId = "Persist.CurveSink",
            InputIds = ["src"]
        });
        return graph;
    }

    /// <summary>区间统计节点（在 X 区间上取 Y 最大值；区间选空时会失败）</summary>
    private static GraphNode StatisticNode(string id, string name, string range) => new()
    {
        Id = id,
        Kind = NodeKind.Algorithm,
        Name = name,
        ToolId = "Curve.SectionStatistics",
        InputIds = ["src"],
        Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["axis"] = "Y",
            ["statistic"] = "Max",
            ["range"] = range
        }
    };

    /// <summary>用指定图跑一批（工具注册表只含本用例用到的两个工具）</summary>
    private static Task<CaseBatchSummary> RunWithGraphAsync(
        ProcessingGraphDefinition graph,
        IReadOnlyList<CaseRecord> cases,
        CaseBatchOptions options)
    {
        DataProcessingToolRegistry registry = new();
        registry.Register(new CurvePersistenceTool());
        registry.Register(new SectionStatisticsTool());

        CaseBatchExporter exporter = new(
            new ProcessingGraphEngine(registry),
            graph,
            new FakeCaseCurveAdapter(expectedSegmentCount: 2),
            renderSources: null,
            imageRenderer: null,
            requiredSourceKeys: ["Go", "Total"]);

        return exporter.RunDirectoryAsync(new CaseScanResult(cases, []), options, null, CancellationToken.None);
    }

    private static Task<CaseBatchSummary> RunAsync(
        string root,
        IReadOnlyList<CaseRecord> cases,
        CaseBatchOptions options,
        IProgress<CaseBatchProgress>? progress = null)
    {
        return CreateExporter().RunDirectoryAsync(
            new CaseScanResult(cases, []), options, progress, CancellationToken.None);
    }

    private static CaseBatchOptions Options(string root, bool renderImages, CaseChartRange? chartRange = null) => new(
        SourceLayout: CaseStorageLayout.Legacy,
        TargetLayout: CaseStorageLayout.Current,
        TargetRoot: Path.Combine(root, "out"),
        ArchiveNameFallback: null,
        RenderImages: renderImages,
        RenderPanelImage: renderImages,
        ChartRange: chartRange);

    private static CaseRecord Record(
        string caseDirectory,
        string serialNumber,
        DateTime? recordTime = null,
        int stationNumber = 1,
        string? archiveName = null) => new(
            caseDirectory,
            serialNumber,
            recordTime ?? new DateTime(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local),
            stationNumber,
            archiveName,
            HasTestInfoFromFile: true);

    private static (string First, string Second) CreateTwoValidCases(string root)
    {
        string first = Path.Combine(root, "src", "SN-A");
        Directory.CreateDirectory(first);
        WriteCurve(Path.Combine(first, "Total.csv"), RoundTripX, RoundTripY);

        string second = Path.Combine(root, "src", "SN-B");
        Directory.CreateDirectory(second);
        WriteCurve(Path.Combine(second, "Total.csv"), RoundTripX, RoundTripY);

        return (first, second);
    }

    private static void WriteCurve(string path, IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        List<string> lines = new(x.Count + 1) { "X,Y" };
        for (int i = 0; i < x.Count; i++)
        {
            lines.Add(string.Format(
                System.Globalization.CultureInfo.InvariantCulture, "{0},{1}", x[i], y[i]));
        }

        File.WriteAllLines(path, lines);
    }

    private static string NewTempRoot() =>
        Path.Combine(Path.GetTempPath(), "case-batch-" + Guid.NewGuid().ToString("N"));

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
