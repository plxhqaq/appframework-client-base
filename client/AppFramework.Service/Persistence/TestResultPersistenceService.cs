using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.History;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Persistence.Spool;
using AppFramework.Service.Statistics;

namespace AppFramework.Service.Persistence
{
    /// <inheritdoc cref="ITestResultPersistenceService" />
    public sealed class TestResultPersistenceService : ITestResultPersistenceService
    {
        private const string LogSource = "Persistence";

        private readonly IConfigManager _configManager;
        private readonly IHistoryRecordService _historyRecordService;
        private readonly IStatisticsService _statisticsService;
        private readonly ISpoolWriter? _spoolWriter;
        private readonly Func<string, ModulePersistenceInfo?>? _modulePersistenceResolver;

        public TestResultPersistenceService(
            IConfigManager configManager,
            IHistoryRecordService historyRecordService,
            IStatisticsService statisticsService,
            ISpoolWriter? spoolWriter = null,
            Func<string, ModulePersistenceInfo?>? modulePersistenceResolver = null)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _historyRecordService = historyRecordService ?? throw new ArgumentNullException(nameof(historyRecordService));
            _statisticsService = statisticsService ?? throw new ArgumentNullException(nameof(statisticsService));
            _spoolWriter = spoolWriter;
            _modulePersistenceResolver = modulePersistenceResolver;
        }

        /// <inheritdoc />
        public async Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context)
        {
            try
            {
                ArgumentNullException.ThrowIfNull(context);

                GraphExecutionResult? result = context.ExecutionResult;
                if (result is null || result.IsEmptyCurve)
                {
                    // 无有效测试数据，不产生历史记录（正常跳过，UI 不告警）
                    return PersistenceSaveResult.Ok(context.SerialNumber, skipped: true);
                }

                DateTime finishedAt = context.FinishedAt ?? DateTime.Now;

                // 按图拓扑筛选：仅保留产出节点直接连到数据持久化节点的测试项（ShouldPersist 由引擎填充）；
                // 顺序已按 SortNumber 升序（引擎保证）。
                PersistencePayload payload = new()
                {
                    SavedAt = finishedAt,
                    OverallOk = result.OverallOk,
                    OverallLevel = result.OverallLevel,
                    ItemResults = [.. result.ItemResults.Where(i => i.ShouldPersist)],
                    Entries = [.. result.PersistenceRequests.SelectMany(request => request.Entries)],
                    ModuleId = context.ModuleId,
                    OperatorName = context.OperatorName
                };

                // 档案「浮点数精度」开关：开启时把载荷内全部浮点按指定小数位收敛（默认 5 位）。
                // 必须在写库/落盘前完成：PayloadJson 与 CSV/Xlsx 均从这份载荷生成，两者保持同口径。
                if (context.SavedValueDecimalPlaces is { } decimalPlaces)
                {
                    payload = SavedValueRounding.Apply(payload, decimalPlaces);
                }

                SoftwareSettings settings = _configManager.Get<SoftwareSettings>();

                // 持久化策略只由「模块声明（ContentKinds）+ 全局开关（EnableRealtimeSave）」决定：
                // 同一测试类型的持久化设置一致，档案级自定义配置已移除
                bool enableRealtimeSave = settings.EnableRealtimeSave;

                string savePath = string.Empty;
                FileSaveFailureKind? fileFailure = null;
                string? fileMessage = null;
                if (enableRealtimeSave)
                {
                    // 开关开启才写磁盘文件（含截图）；失败不再仅记日志，而是归类后随结果上报，路径留空不阻塞入库
                    (savePath, fileFailure, fileMessage) = await WriteFilesAsync(settings, context, payload, finishedAt).ConfigureAwait(false);
                }
                bool fileWriteOk = fileFailure is null;

                bool hasPayloadData = payload.ItemResults.Count > 0
                    || payload.Entries.Count > 0
                    || context.PanelPng is not null;

                HistoryRecord record = new()
                {
                    HistoryRecordId = Guid.NewGuid(),
                    Result = result.OverallOk ? ResultType.OK : ResultType.NG,
                    ResultLevel = result.OverallLevel ?? string.Empty,
                    SerialNumber = context.SerialNumber ?? string.Empty,
                    WorkStationNumber = $"{context.StationNumber}#工位",
                    ArchiveName = context.ArchiveName ?? string.Empty,
                    RecordTime = finishedAt,
                    RunTimeSeconds = context.StartedAt.HasValue ? (finishedAt - context.StartedAt.Value).TotalSeconds : 0,
                    TestFileSavePath = context.TestFileSavePathOverride ?? savePath,
                    ModuleId = context.ModuleId,
                    OperatorName = context.OperatorName
                };

                if (!hasPayloadData)
                {
                    // 无持久化数据与面板截图时仅写历史行（不写数据行；曲线图不入库故不参与此判定）
                    ServiceOperateResult<int> historyOnly = _historyRecordService.InsertHistoryRecords([record]);
                    if (!historyOnly.IsSuccess)
                    {
                        AppLogger.Error($"历史记录写入失败：{historyOnly.Message}", historyOnly.Exception, LogSource, category: LogCategory.Data);
                        await WriteToSpoolIfNeededAsync(record, null).ConfigureAwait(false);
                        return BuildResult(dbSaved: false, fileWriteOk, fileFailure, fileMessage, context);
                    }

                    // 数据统计增量更新（计数器/每日统计，不触发全量重查）
                    _statisticsService.AddRecord(record, record.ModuleId);
                    return BuildResult(dbSaved: true, fileWriteOk, fileFailure, fileMessage, context);
                }

                // C5: 将 PayloadJson 与面板截图外移到文件系统，库中只存路径。
                // 曲线图（ChartPng）不再持久化：原始曲线点数据已在 payload 里，可重建；
                // 导出时若需要图片可由曲线数据重新渲染（不存则每轮约省 0.5–2MB，对存储期限影响显著）。
                // H7-B: 编解码收敛到 PersistencePayloadCodec（写侧统一 STJ，Version 由 Codec 置为 CurrentVersion）
                (string payloadJson, int payloadVersion) = PersistencePayloadCodec.Serialize(payload);

                HistoryRecordData data = new()
                {
                    HistoryRecordId = record.HistoryRecordId,
                    PayloadVersion = payloadVersion,
                    CreateTime = finishedAt
                };

                // 不传 ChartPng——曲线图不持久化（可由 payload 中曲线数据重建）；PanelPng 不可重建仍存
                (string? payloadPath, string? _, string? panelPath) =
                    HistoryFileStorage.WriteFiles(record.HistoryRecordId, payloadJson, null, context.PanelPng);

                if (payloadPath is not null)
                {
                    data.PayloadFilePath = payloadPath;
                }
                else
                {
                    data.PayloadJson = payloadJson;
                }

                // 曲线图不入库（不写 ChartFilePath / ScreenshotChartPng）——由 payload 中曲线数据可按需重建

                if (panelPath is not null)
                {
                    data.PanelFilePath = panelPath;
                }
                else if (context.PanelPng is not null)
                {
                    data.ScreenshotPanelPng = context.PanelPng;
                }

                // 数据库总保存：历史行 + 数据行原子写入
                ServiceOperateResult<int> insert = await _historyRecordService
                    .InsertHistoryRecordWithDataAsync(record, data)
                    .ConfigureAwait(false);
                if (!insert.IsSuccess)
                {
                    AppLogger.Error($"测试数据入库失败：{insert.Message}", insert.Exception, LogSource, category: LogCategory.Data);
                    await WriteToSpoolIfNeededAsync(record, data).ConfigureAwait(false);
                    return BuildResult(dbSaved: false, fileWriteOk, fileFailure, fileMessage, context);
                }

                // 数据统计增量更新（计数器/每日统计，不触发全量重查）
                _statisticsService.AddRecord(record, record.ModuleId);

                AppLogger.Info(
                    $"测试数据已保存：{record.WorkStationNumber} 序列号[{record.SerialNumber}] 结果[{record.Result}]" +
                    (savePath.Length > 0 ? $" 目录[{savePath}]" : " 未开启实时存盘"),
                    LogSource, category: LogCategory.Data);

                return BuildResult(dbSaved: true, fileWriteOk, fileFailure, fileMessage, context);
            }
            catch (Exception ex)
            {
                // 持久化失败不影响测试流程（写盘异常已在 WriteFiles 内吞并归类，此处为入库/序列化等意外失败）
                AppLogger.Error($"测试结果持久化失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
                return new PersistenceSaveResult
                {
                    DatabaseSaved = false,
                    FileWriteOk = true,
                    SerialNumber = context?.SerialNumber,
                };
            }
        }

        private static PersistenceSaveResult BuildResult(
            bool dbSaved, bool fileWriteOk, FileSaveFailureKind? fileFailure, string? fileMessage, TestResultPersistenceContext context)
            => new()
            {
                DatabaseSaved = dbSaved,
                FileWriteOk = fileWriteOk,
                FileFailure = fileFailure,
                FileMessage = fileMessage,
                SerialNumber = context.SerialNumber,
            };

        /// <summary>
        /// C4: 入库失败时写入 Spool 兜底，确保数据不丢失。
        /// </summary>
        private async Task WriteToSpoolIfNeededAsync(HistoryRecord record, HistoryRecordData? data)
        {
            if (_spoolWriter is null)
            {
                return;
            }
            await _spoolWriter.WriteAsync(record, data).ConfigureAwait(false);
        }

        /// <summary>
        /// 实时存盘（开关开启时）。写盘可能含数万点曲线与截图，放到线程池执行避免阻塞调用线程；
        /// 失败除记日志外，经 <see cref="FileSaveExceptionClassifier"/> 归类，随路径一起以元组返回（路径留空不阻塞入库）。
        /// <para>
        /// 模块化调度：通过 _modulePersistenceResolver 获取模块声明的 ContentKinds（唯一策略源），
        /// 无声明时使用 All（全量写入，向后兼容）。
        /// </para>
        /// </summary>
        private async Task<(string Path, FileSaveFailureKind? Failure, string? Message)> WriteFilesAsync(
            SoftwareSettings settings, TestResultPersistenceContext context, PersistencePayload payload,
            DateTime finishedAt)
        {
            try
            {
                // 解析模块持久化声明：无 resolver 或无声明 → 全量默认（向后兼容）
                ModulePersistenceInfo moduleInfo = _modulePersistenceResolver?.Invoke(context.ModuleId)
                    ?? new ModulePersistenceInfo(PersistenceContentKind.All, Array.Empty<(PersistenceContentKind, Func<ModuleContentGenerationContext, IReadOnlyList<(string, byte[])>>)>());

                TestRunFileContext fileContext = new()
                {
                    // 存盘目录里存的是可写的 %APPROOT% 占位符形式，落地前必须展开（否则占位符会被当成相对目录名）
                    RootPath = AppPathPlaceholder.Resolve(settings.SaveFilePath),
                    ArchiveName = context.ArchiveName,
                    StationNumber = context.StationNumber,
                    SerialNumber = context.SerialNumber,
                    RecordTime = finishedAt,
                    WriteRollingSummaries = true
                };

                string path = await Task.Run(() =>
                    PersistRunFiles(fileContext, context, payload, finishedAt, moduleInfo)).ConfigureAwait(false);

                return (path, null, null);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"测试数据写盘失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
                FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
                return (string.Empty, kind, FileSaveExceptionClassifier.LocalizedMessage(kind));
            }
        }

        /// <summary>
        /// 按模块声明生成一次测试的运行目录与文件：SaveFileGenerator 非 null 时完全替代默认模板，
        /// 否则写默认模板并叠加 FileContentProviders。抽为 internal 供测试直接验证自定义存盘分支。
        /// </summary>
        internal static string PersistRunFiles(
            TestRunFileContext fileContext,
            TestResultPersistenceContext context,
            PersistencePayload payload,
            DateTime finishedAt,
            ModulePersistenceInfo moduleInfo)
        {
            // 模块声明自定义目录布局时按其相对路径落盘，否则使用框架默认目录
            string runDirectory = ResolveRunDirectory(fileContext, context, moduleInfo);

            // 从 payload 提取曲线字典供模块内容生成使用
            Dictionary<string, CurveData> curves = new(StringComparer.Ordinal);
            foreach (PersistenceEntry entry in payload.Entries)
            {
                if (entry.Kind == DataKind.Curve && entry.Curve is not null)
                {
                    curves[entry.SourceName] = entry.Curve;
                }
            }

            // 模块定义存盘目录结构与文件内容时，完全替代框架默认模板与滚动汇总
            IReadOnlyList<(string RelativePath, byte[] Content)>? customFiles = null;
            if (moduleInfo.SaveFileGenerator is not null)
            {
                ModuleSaveGenerationContext saveCtx = new(
                    ArchiveName: context.ArchiveName ?? string.Empty,
                    SerialNumber: context.SerialNumber ?? string.Empty,
                    StationNumber: context.StationNumber.ToString(),
                    RecordTime: finishedAt,
                    RunDirectoryName: Path.GetFileName(runDirectory),
                    ExecutionResult: context.ExecutionResult,
                    Payload: payload,
                    ChartPng: context.ChartPng,
                    PanelPng: context.PanelPng,
                    Curves: curves);
                customFiles = moduleInfo.SaveFileGenerator(saveCtx);
            }

            if (customFiles is not null)
            {
                TestDataFileWriter.WriteModuleContent(runDirectory, customFiles);
                if (moduleInfo.SummaryFileGenerator is not null)
                {
                    double runTimeSeconds = context.StartedAt.HasValue
                        ? (finishedAt - context.StartedAt.Value).TotalSeconds
                        : 0;
                    ModuleSummaryGenerationContext summaryCtx = new(
                        fileContext.RootPath,
                        [
                            new ModuleSummaryRecord(
                                context.ArchiveName ?? string.Empty,
                                context.SerialNumber ?? string.Empty,
                                context.StationNumber.ToString(),
                                finishedAt,
                                payload,
                                context.ExecutionResult?.OverallOk ?? payload.OverallOk,
                                runTimeSeconds)
                        ],
                        AppendExisting: true);
                    IReadOnlyList<(string RelativePath, byte[] Content)> summaryFiles =
                        moduleInfo.SummaryFileGenerator(summaryCtx);
                    if (summaryFiles.Count > 0)
                    {
                        TestDataFileWriter.WriteModuleContent(fileContext.RootPath, summaryFiles);
                    }
                }
                return runDirectory;
            }

            PersistenceContentKind effectiveKinds = moduleInfo.ContentKinds;

            // 未定义自定义存盘内容：写框架默认模板（按模块声明的 contentKinds 调度）
            TestDataFileWriter.WriteDefaultContent(
                runDirectory, fileContext, payload, effectiveKinds, context.ChartPng, context.PanelPng);

            // 再写模块自定义补充内容（如果有提供者）——叠加在默认模板之上
            if (moduleInfo.FileContentProviders.Count > 0)
            {
                ModuleContentGenerationContext contentCtx = new(
                    ArchiveName: context.ArchiveName ?? string.Empty,
                    SerialNumber: context.SerialNumber ?? string.Empty,
                    StationNumber: context.StationNumber.ToString(),
                    ExecutionResult: context.ExecutionResult,
                    Payload: payload,
                    ChartPng: context.ChartPng,
                    PanelPng: context.PanelPng,
                    Curves: curves);

                foreach (var (kind, generateContent) in moduleInfo.FileContentProviders)
                {
                    if (effectiveKinds.HasFlag(kind))
                    {
                        var items = generateContent(contentCtx);
                        if (items.Count > 0)
                        {
                            TestDataFileWriter.WriteModuleContent(runDirectory, items);
                        }
                    }
                }
            }

            return runDirectory;
        }

        private static string ResolveRunDirectory(
            TestRunFileContext fileContext,
            TestResultPersistenceContext context,
            ModulePersistenceInfo moduleInfo)
        {
            string? relative = moduleInfo.RunDirectoryResolver?.Invoke(new ModuleRunLayoutGenerationContext(
                fileContext.RootPath,
                context.ArchiveName ?? string.Empty,
                context.SerialNumber ?? string.Empty,
                context.StationNumber.ToString(),
                fileContext.RecordTime));
            if (string.IsNullOrWhiteSpace(relative))
            {
                return TestDataFileWriter.CreateRunDirectory(fileContext);
            }

            string root = Path.GetFullPath(fileContext.RootPath);
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(root, relative));
            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"模块运行目录路径越界：{relative}");
            }

            Directory.CreateDirectory(fullPath);
            return fullPath;
        }
    }
}
