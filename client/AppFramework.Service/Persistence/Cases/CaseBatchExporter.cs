using System.Diagnostics;
using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Profile.Serialization;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 批量导出编排器（框架通用能力，可单测：不依赖任何 UI 与图形环境）。
    /// <para>
    /// 逐条顺序执行：定位总曲线 → 读曲线 → 模块规则切段 → 校验数据链输入 → 跑数据链 → 渲染图像 → 按目标结构写盘。
    /// 每条独立 try/catch，异常不扩散；进度回调在每条完成后上报一次。
    /// </para>
    /// <para>
    /// 顺序执行（不做并行）是刻意选择：总量与内存可控、进度线性、错误可精确归因到「第几条」。
    /// </para>
    /// </summary>
    public sealed class CaseBatchExporter
    {
        /// <summary>日志来源（与其它后台服务同口径）</summary>
        private const string LogSource = "CaseBatchExporter";

        private readonly ProcessingGraphEngine _engine;
        private readonly ProcessingGraphDefinition _graph;
        private readonly ICaseCurveAdapter? _adapter;
        private readonly CaseRenderSources? _renderSources;
        private readonly ICaseImageRenderer? _imageRenderer;
        private readonly IReadOnlyList<string> _requiredSourceKeys;

        private bool _warnedNoRenderer;

        /// <summary>
        /// 构造编排器。
        /// </summary>
        /// <param name="engine">数据链执行引擎</param>
        /// <param name="graph">数据链图（构造时做一次 JSON 快照，后台执行期间用户改图不影响本批次）</param>
        /// <param name="adapter">模块曲线适配器（null → 只能走内存源且不写老结构）</param>
        /// <param name="renderSources">模块图像能力汇总（null → 不生成图像）</param>
        /// <param name="imageRenderer">图像渲染器（null → 不生成图像并记一次提示）</param>
        /// <param name="requiredSourceKeys">数据链需要的数据源键（缺一个即失败并列出键名）</param>
        public CaseBatchExporter(
            ProcessingGraphEngine engine,
            ProcessingGraphDefinition graph,
            ICaseCurveAdapter? adapter,
            CaseRenderSources? renderSources,
            ICaseImageRenderer? imageRenderer,
            IReadOnlyList<string> requiredSourceKeys)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            ArgumentNullException.ThrowIfNull(graph);

            // 图快照：批次执行期间用户继续编辑档案不影响本条批次的结果
            _graph = TryClone(graph);
            _adapter = adapter;
            _renderSources = renderSources;
            _imageRenderer = imageRenderer;
            _requiredSourceKeys = requiredSourceKeys ?? [];
        }

        /// <summary>
        /// 按目录扫描结果批量导出。
        /// </summary>
        /// <param name="scan">目录扫描结果</param>
        /// <param name="options">导出选项</param>
        /// <param name="progress">进度回调（可为 null）</param>
        /// <param name="token">取消令牌</param>
        public Task<CaseBatchSummary> RunDirectoryAsync(
            CaseScanResult scan,
            CaseBatchOptions options,
            IProgress<CaseBatchProgress>? progress,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(scan);
            ArgumentNullException.ThrowIfNull(options);

            // 刻意不把 token 传给 Task.Run：预取消时也要先进入 RunCore，把逐条标记成 Cancelled
            // 并返回 Summary.Cancelled=true（否则调用方拿到的是 TaskCanceledException，拿不到明细）
            return Task.Run(() => RunCore(scan.Cases, options, progress, token));
        }

        /// <summary>
        /// 用预览页当前内存曲线导出单条（跳过扫描与切段）。
        /// <para>需求「两者都要」的第二路：用户手工改过曲线点后直接按内存曲线重算并导出。</para>
        /// </summary>
        /// <param name="inputs">内存中的数据链输入</param>
        /// <param name="caseInfo">该条的测试信息（预览页当前序列号/工位/时间/档案）</param>
        /// <param name="options">导出选项</param>
        /// <param name="progress">进度回调（可为 null）</param>
        /// <param name="token">取消令牌</param>
        public Task<CaseBatchSummary> RunMemoryAsync(
            IReadOnlyDictionary<string, CurveData> inputs,
            CaseRecord caseInfo,
            CaseBatchOptions options,
            IProgress<CaseBatchProgress>? progress,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(inputs);
            ArgumentNullException.ThrowIfNull(caseInfo);
            ArgumentNullException.ThrowIfNull(options);

            return Task.Run(() =>
            {
                if (token.IsCancellationRequested)
                {
                    return new CaseBatchSummary([], true, null);
                }

                _warnedNoRenderer = false;
                Dictionary<string, CurveData> filled = WithMergedTotal(inputs);
                CaseBatchItemResult item = ExportOne(caseInfo, filled, CaseStorageLayout.Current, options, token, timing: null);
                progress?.Report(new CaseBatchProgress(1, 1, caseInfo.SerialNumber, item));
                return new CaseBatchSummary([item], item.Status == CaseBatchItemStatus.Cancelled, null);
            });
        }

        /// <summary>逐条执行主体</summary>
        private CaseBatchSummary RunCore(
            IReadOnlyList<CaseRecord> cases,
            CaseBatchOptions options,
            IProgress<CaseBatchProgress>? progress,
            CancellationToken token)
        {
            _warnedNoRenderer = false;
            List<CaseBatchItemResult> items = new(cases.Count);
            bool cancelled = false;
            string? fatalError = null;
            BatchTimingAccumulator timing = new();
            Stopwatch totalWatch = Stopwatch.StartNew();

            try
            {
                for (int i = 0; i < cases.Count; i++)
                {
                    CaseRecord caseInfo = cases[i];
                    if (cancelled || token.IsCancellationRequested)
                    {
                        cancelled = true;
                        CaseBatchItemResult skipped = new(
                            caseInfo.CaseDirectory, caseInfo.SerialNumber, caseInfo.RecordTime, CaseBatchItemStatus.Cancelled);
                        items.Add(skipped);
                        progress?.Report(new CaseBatchProgress(i + 1, cases.Count, caseInfo.SerialNumber, skipped));
                        continue;
                    }

                    CaseBatchItemResult item = ExportOne(caseInfo, null, options.SourceLayout, options, token, timing);
                    if (item.Status == CaseBatchItemStatus.Cancelled)
                    {
                        cancelled = true;
                    }

                    items.Add(item);
                    progress?.Report(new CaseBatchProgress(i + 1, cases.Count, caseInfo.SerialNumber, item));
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                // 整体异常（非逐条失败）由 Summary.FatalError 承载，已完成的条目仍返回
                fatalError = string.Format(
                    CultureInfo.CurrentCulture, LanguageManager.Instance["PRV_BatchErrExecuteFormat"], ex.Message);
            }

            totalWatch.Stop();
            CaseBatchTiming summaryTiming = new(
                totalWatch.ElapsedMilliseconds,
                timing.ReadMs,
                timing.ExecuteMs,
                timing.RenderChartMs,
                timing.RenderPanelMs,
                timing.WriteMs);

            // 一行汇总到日志：现场反馈「慢」时先看这里定位到具体阶段，不再靠猜
            AppLogger.Info(
                $"批量导出完成：{items.Count} 条，总计 {FormatSeconds(summaryTiming.TotalMs)}s" +
                $"（读曲线 {FormatSeconds(timing.ReadMs)}s / 执行 {FormatSeconds(timing.ExecuteMs)}s" +
                $" / 图表 {FormatSeconds(timing.RenderChartMs)}s / 面板 {FormatSeconds(timing.RenderPanelMs)}s" +
                $" / 写盘 {FormatSeconds(timing.WriteMs)}s）",
                LogSource, category: LogCategory.Data);

            return new CaseBatchSummary(items, cancelled, fatalError, summaryTiming);
        }

        /// <summary>
        /// 处理一条明细数据。失败点分级：
        /// 找不到总曲线/读不了 → Skipped；切段数不符/缺数据源/整条无可用结果/写盘异常 → Failed。
        /// 部分节点或测试项算不出结果不算失败：照常导出，只在结果行上记一条警告。
        /// </summary>
        /// <param name="caseInfo">该条测试信息</param>
        /// <param name="preloadedInputs">已备好的数据链输入（内存源模式；null 表示从目录读总曲线再切段）</param>
        /// <param name="sourceLayout">源存盘结构</param>
        /// <param name="options">导出选项</param>
        /// <param name="token">取消令牌</param>
        private CaseBatchItemResult ExportOne(
            CaseRecord caseInfo,
            IReadOnlyDictionary<string, CurveData>? preloadedInputs,
            CaseStorageLayout sourceLayout,
            CaseBatchOptions options,
            CancellationToken token,
            BatchTimingAccumulator? timing)
        {
            List<string> warnings = [];
            if (!caseInfo.HasTestInfoFromFile && preloadedInputs is null)
            {
                // 序列号/时间不是从源数据的汇总 CSV 取到的：提示结果可能不完整（需求 4 的护栏）
                warnings.Add(LanguageManager.Instance["PRV_BatchWarnTestInfoFallback"]);
            }

            Stopwatch readWatch = Stopwatch.StartNew();
            IReadOnlyDictionary<string, CurveData>? inputs = preloadedInputs;
            try
            {
                if (inputs is null)
                {
                    if (_adapter is null)
                    {
                        return Fail(caseInfo, CaseBatchItemStatus.Skipped, "PRV_BatchErrMissingTotalFormat", caseInfo.SerialNumber);
                    }

                    string? totalFile = CaseCurveLocatorSearch.FindFirst(
                        caseInfo.CaseDirectory, _adapter.GetTotalCurveLocators(sourceLayout));
                    if (totalFile is null)
                    {
                        return Fail(caseInfo, CaseBatchItemStatus.Skipped, "PRV_BatchErrMissingTotalFormat", caseInfo.SerialNumber);
                    }

                    if (!CurveFileIO.TryReadCurve(totalFile, out CurveData? totalCurve, out string? readError)
                        || totalCurve is not { Count: > 1 })
                    {
                        return Fail(caseInfo, CaseBatchItemStatus.Skipped, "PRV_BatchErrReadCurveFormat",
                            caseInfo.SerialNumber, readError ?? string.Empty);
                    }

                    if (!_adapter.TrySplitTotalCurve(totalCurve, out IReadOnlyDictionary<string, CurveData> split, out string? splitError))
                    {
                        return Fail(caseInfo, CaseBatchItemStatus.Failed, "PRV_BatchErrSplitFormat",
                            caseInfo.SerialNumber, splitError ?? string.Empty);
                    }

                    inputs = split;
                }
            }
            finally
            {
                // 提前返回也要记这一段：跳过/失败的条目同样耗了读盘时间
                readWatch.Stop();
                if (timing is not null)
                {
                    timing.ReadMs += readWatch.ElapsedMilliseconds;
                }
            }

            string[] missing = _requiredSourceKeys
                .Where(key => !inputs.ContainsKey(key) || inputs[key].IsEmpty)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (missing.Length > 0)
            {
                return Fail(caseInfo, CaseBatchItemStatus.Failed, "PRV_BatchErrMissingSourcesFormat",
                    caseInfo.SerialNumber, string.Join(", ", missing));
            }

            GraphExecutionResult result;
            Stopwatch executeWatch = Stopwatch.StartNew();
            try
            {
                result = _engine.Execute(_graph, inputs, token);
            }
            catch (OperationCanceledException)
            {
                return new CaseBatchItemResult(
                    caseInfo.CaseDirectory, caseInfo.SerialNumber, caseInfo.RecordTime, CaseBatchItemStatus.Cancelled);
            }
            catch (Exception ex)
            {
                return Fail(caseInfo, CaseBatchItemStatus.Failed, "PRV_BatchErrExecuteFormat",
                    caseInfo.SerialNumber, ex.Message);
            }
            finally
            {
                executeWatch.Stop();
                if (timing is not null)
                {
                    timing.ExecuteMs += executeWatch.ElapsedMilliseconds;
                }
            }

            token.ThrowIfCancellationRequested();

            // 与预览页同一口径：一条明细只要还剩可用结果就照常导出，个别节点/测试项算不出东西
            // 只记该条的警告（老程序同样是缺的那几项留空、数据照存）。只有「整条没有任何可用结果」
            // 才判失败——否则一条档案里某个测试项区间选空，整批 300 多条都会变成失败。
            string? fatalError = CollectFatalExecutionError(result);
            if (fatalError is not null)
            {
                return Fail(caseInfo, CaseBatchItemStatus.Failed, "PRV_BatchErrExecuteFormat",
                    caseInfo.SerialNumber, fatalError);
            }

            string? partialError = CollectExecutionError(result);
            if (partialError is not null)
            {
                warnings.Add(string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchWarnPartialResultFormat"], partialError));
            }

            PersistencePayload payload = new()
            {
                SavedAt = caseInfo.RecordTime,
                OverallOk = result.OverallOk,
                OverallLevel = result.OverallLevel,
                ItemResults = [.. result.ItemResults.Where(item => item.ShouldPersist)],
                Entries = [.. result.PersistenceRequests.SelectMany(request => request.Entries)]
            };

            CaseImages images = RenderImages(caseInfo, payload, inputs, options, token);
            warnings.AddRange(images.Warnings);
            if (timing is not null)
            {
                timing.RenderChartMs += images.ChartRenderMs;
                timing.RenderPanelMs += images.PanelRenderMs;
            }

            Stopwatch writeWatch = Stopwatch.StartNew();
            try
            {
                string output = CaseLayoutWriter.Write(
                    options.TargetLayout,
                    options.TargetRoot,
                    caseInfo.ArchiveName,
                    caseInfo.StationNumber,
                    caseInfo.SerialNumber,
                    caseInfo.RecordTime,
                    payload,
                    inputs,
                    images.ChartPng,
                    images.PanelPng,
                    options.TargetLayout == CaseStorageLayout.Legacy ? _adapter?.GetLegacyCurveFileSchema() : null,
                    _adapter,
                    warnings);

                return new CaseBatchItemResult(
                    caseInfo.CaseDirectory,
                    caseInfo.SerialNumber,
                    caseInfo.RecordTime,
                    CaseBatchItemStatus.Succeeded,
                    output,
                    null,
                    warnings.Count == 0 ? null : warnings);
            }
            catch (OperationCanceledException)
            {
                return new CaseBatchItemResult(
                    caseInfo.CaseDirectory, caseInfo.SerialNumber, caseInfo.RecordTime, CaseBatchItemStatus.Cancelled);
            }
            catch (Exception ex)
            {
                return Fail(caseInfo, CaseBatchItemStatus.Failed, "PRV_BatchErrWriteFormat",
                    caseInfo.SerialNumber, ex.Message);
            }
            finally
            {
                writeWatch.Stop();
                if (timing is not null)
                {
                    timing.WriteMs += writeWatch.ElapsedMilliseconds;
                }
            }
        }

        /// <summary>
        /// 渲染图像（图像是副产物：任何失败只记 warning，不改变条目状态）。
        /// </summary>
        private CaseImages RenderImages(
            CaseRecord caseInfo,
            PersistencePayload payload,
            IReadOnlyDictionary<string, CurveData> inputs,
            CaseBatchOptions options,
            CancellationToken token)
        {
            if (!options.RenderImages)
            {
                return CaseImages.Empty;
            }

            CaseChartSpec? spec = _renderSources?.ChartSpec?.GetChartSpec(
                new CaseChartRenderContext(
                    caseInfo.SerialNumber, caseInfo.StationNumber, caseInfo.ArchiveName,
                    caseInfo.RecordTime, options.TargetLayout));

            // 固定范围在「模块声明之后、注入标注点之前」套用：模块仍可各自给默认范围，
            // 用户在本批次选定的矩形范围只覆盖这一批的图表输出（不改档案，也不改自动缩放能力）。
            spec = options.ChartRange?.Apply(spec) ?? spec;

            string? panelJson = options.TargetLayout == CaseStorageLayout.Legacy
                ? _renderSources?.PanelTemplate?.GetLegacyStationPanelTemplateJson()
                : null;

            if (_imageRenderer is null)
            {
                if (!_warnedNoRenderer)
                {
                    // 只提示一次，避免逐条刷屏
                    _warnedNoRenderer = true;
                    return new CaseImages(null, null, [LanguageManager.Instance["PRV_BatchWarnNoRenderer"]]);
                }

                return CaseImages.Empty;
            }

            if (spec is null && panelJson is null)
            {
                return CaseImages.Empty;
            }

            try
            {
                return _imageRenderer.Render(
                    new CaseImageRequest(
                        options.TargetLayout,
                        spec,
                        panelJson,
                        options.RenderImages,
                        options.RenderPanelImage,
                        caseInfo,
                        payload,
                        inputs,
                        null),
                    token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new CaseImages(
                    null,
                    null,
                    [string.Format(
                        CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_BatchWarnImageFormat"],
                        LanguageManager.Instance["PRV_BatchRenderImages"],
                        ex.Message)]);
            }
        }

        /// <summary>
        /// 整条确实没有可用结果时才返回原因（空曲线 / 有测试项但一个都没算出来）；
        /// 其余情况返回 null，由 <see cref="CollectExecutionError"/> 降级为警告。
        /// </summary>
        private static string? CollectFatalExecutionError(GraphExecutionResult result)
        {
            if (result.IsEmptyCurve)
            {
                return "IsEmptyCurve";
            }

            // 一个测试项都没算出来 = 图与这份数据根本不匹配（例如整条链都依赖缺失的数据源），
            // 此时写出去的汇总数据只剩空壳，判失败比「成功但全空」更诚实。
            if (result.ItemResults.Count > 0 && result.ItemResults.All(item => !item.IsSuccess))
            {
                return CollectExecutionError(result);
            }

            return null;
        }

        /// <summary>
        /// 汇总执行失败明细（节点失败 + 测试项计算失败）；无失败返回 null。
        /// 空曲线不在这里（它由 <see cref="CollectFatalExecutionError"/> 处理）。
        /// </summary>
        private static string? CollectExecutionError(GraphExecutionResult result)
        {
            List<string> parts = [];

            foreach (TestItemResult item in result.ItemResults)
            {
                if (!item.IsSuccess && !string.IsNullOrWhiteSpace(item.Error))
                {
                    parts.Add($"{item.ItemName}: {item.Error}");
                }
            }

            foreach (NodeExecutionResult node in result.NodeResults)
            {
                if (!node.IsSuccess && !string.IsNullOrWhiteSpace(node.Error))
                {
                    parts.Add($"{node.Name}: {node.Error}");
                }
            }

            return parts.Count == 0 ? null : string.Join("; ", parts.Distinct(StringComparer.Ordinal));
        }

        /// <summary>内存源模式下补齐 Total 键（模块能拼回就补，失败忽略、不影响导出）</summary>
        private Dictionary<string, CurveData> WithMergedTotal(IReadOnlyDictionary<string, CurveData> inputs)
        {
            Dictionary<string, CurveData> filled = new(inputs, StringComparer.Ordinal);
            if (_adapter is null
                || (filled.TryGetValue(_adapter.TotalSourceKey, out CurveData? existing) && existing is { Count: > 0 }))
            {
                return filled;
            }

            if (_adapter.TryMergeInputs(inputs, out CurveData? merged, out _) && merged is { Count: > 0 })
            {
                filled[_adapter.TotalSourceKey] = merged;
            }

            return filled;
        }

        /// <summary>按本地化模板组装失败结果</summary>
        private static CaseBatchItemResult Fail(
            CaseRecord caseInfo, CaseBatchItemStatus status, string formatKey, params object[] args)
        {
            string text = args.Length == 0
                ? LanguageManager.Instance[formatKey]
                : string.Format(CultureInfo.CurrentCulture, LanguageManager.Instance[formatKey], args);
            return new CaseBatchItemResult(
                caseInfo.CaseDirectory, caseInfo.SerialNumber, caseInfo.RecordTime, status, null, text);
        }

        /// <summary>毫秒 → 秒（一位小数；日志与界面摘要共用同一口径）</summary>
        private static string FormatSeconds(long milliseconds)
        {
            return (milliseconds / 1000d).ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 批次内的分段耗时累加器（只在编排器内部用，不对外暴露）。
        /// </summary>
        private sealed class BatchTimingAccumulator
        {
            public long ReadMs { get; set; }

            public long ExecuteMs { get; set; }

            public long RenderChartMs { get; set; }

            public long RenderPanelMs { get; set; }

            public long WriteMs { get; set; }
        }

        /// <summary>图快照（JSON 往返；极端情况下失败则退回原图，不阻塞导出）</summary>
        private static ProcessingGraphDefinition TryClone(ProcessingGraphDefinition graph)
        {
            try
            {
                return ProfileJson.Clone(graph);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
            {
                return graph;
            }
        }
    }
}
