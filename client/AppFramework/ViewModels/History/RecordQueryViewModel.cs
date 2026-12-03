using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Service;
using AppFramework.Data.Service.History;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Module;
using AppFramework.Service.Persistence;
using AppFramework.Service.Persistence.Models;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using HandyControl.Collections;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.History
{
    /// <summary>模块筛选下拉项（ModuleId + 本地化显示名）</summary>
    public sealed record ModuleFilterItem(string ModuleId, string DisplayName);

    public class RecordQueryViewModel : ViewModelBase
    {
        private readonly IHistoryRecordService _historyRecordService;
        private readonly INotificationService _notification;
        private readonly IReadOnlyList<IExportFormatProvider> _exportFormatProviders;
        private readonly ITestModuleRegistry? _moduleRegistry;

        #region 查询条件
        private string _serialNumber = string.Empty;
        public string SerialNumber
        {
            get => _serialNumber;
            set
            {
                this.RaiseAndSetIfChanged(ref _serialNumber, value);
                FilterSerialNumberItems(value);
            }
        }

        private ResultType? _result;
        public ResultType? Result
        {
            get => _result;
            set => this.RaiseAndSetIfChanged(ref _result, value);
        }

        private string _workStationNumber = string.Empty;
        public string WorkStationNumber
        {
            get => _workStationNumber;
            set
            {
                this.RaiseAndSetIfChanged(ref _workStationNumber, value);
                FilterWorkStationItems(value);
            }
        }

        private string _archiveName = string.Empty;
        public string ArchiveName
        {
            get => _archiveName;
            set
            {
                this.RaiseAndSetIfChanged(ref _archiveName, value);
                FilterArchiveNameItems(value);
            }
        }

        private string _resultLevel = string.Empty;
        public string ResultLevel
        {
            get => _resultLevel;
            set
            {
                this.RaiseAndSetIfChanged(ref _resultLevel, value);
                FilterResultLevelItems(value);
            }
        }

        private string? _selectedModuleId;
        public string? SelectedModuleId
        {
            get => _selectedModuleId;
            set => this.RaiseAndSetIfChanged(ref _selectedModuleId, value);
        }

        private string? _selectedOperatorName;
        public string? SelectedOperatorName
        {
            get => _selectedOperatorName;
            set => this.RaiseAndSetIfChanged(ref _selectedOperatorName, value);
        }

        private DateTime? _startTime;
        public DateTime? StartTime
        {
            get => _startTime;
            set => this.RaiseAndSetIfChanged(ref _startTime, value);
        }

        private DateTime? _endTime;
        public DateTime? EndTime
        {
            get => _endTime;
            set => this.RaiseAndSetIfChanged(ref _endTime, value);
        }
        #endregion

        #region 智能补全
        public ManualObservableCollection<string> SerialNumberItems { get; set; } = new();

        private List<string> _serialNumberList = [];

        public ManualObservableCollection<string> ArchiveNameItems { get; set; } = new();

        private List<string> _archiveNameList = [];

        public ManualObservableCollection<string> WorkStationItems { get; set; } = new();

        private List<string> _workStationList = [];

        public ManualObservableCollection<string> ResultLevelItems { get; set; } = new();

        private List<string> _resultLevelList = [];

        /// <summary>测试类型筛选下拉数据源</summary>
        public ObservableCollection<ModuleFilterItem> ModuleFilterItems { get; } = [];

        /// <summary>测试用户筛选下拉数据源</summary>
        public ObservableCollection<string> OperatorNameFilterItems { get; } = [];

        private IReadOnlyDictionary<string, string> _moduleDisplayNames = new Dictionary<string, string>();

        /// <summary>ModuleId→本地化显示名快照（整体替换实例，供表格「测试类型」列 MultiBinding 解析）</summary>
        public IReadOnlyDictionary<string, string> ModuleDisplayNames
        {
            get => _moduleDisplayNames;
            set => this.RaiseAndSetIfChanged(ref _moduleDisplayNames, value);
        }

        // 上一轮 distinct 快照：用于「内容未变则跳过重建」判断（重建 Clear+Add 会把 ComboBox 选中重置回「全部」）
        private IReadOnlyList<string> _lastModuleIds = [];
        private IReadOnlyList<string> _lastOperatorNames = [];

        private void FilterSerialNumberItems(string key)
        {
            SerialNumberItems.CanNotify = false;

            SerialNumberItems.Clear();

            foreach (var data in _serialNumberList)
            {
                if (data.Contains(key, StringComparison.CurrentCultureIgnoreCase))
                {
                    SerialNumberItems.Add(data);
                }
            }

            SerialNumberItems.CanNotify = true;
        }

        private void FilterArchiveNameItems(string key)
        {
            ArchiveNameItems.CanNotify = false;

            ArchiveNameItems.Clear();

            foreach (var data in _archiveNameList)
            {
                if (data.Contains(key, StringComparison.CurrentCultureIgnoreCase))
                {
                    ArchiveNameItems.Add(data);
                }
            }

            ArchiveNameItems.CanNotify = true;
        }

        private void FilterWorkStationItems(string key)
        {
            WorkStationItems.CanNotify = false;

            WorkStationItems.Clear();

            foreach (var data in _workStationList)
            {
                if (data.Contains(key, StringComparison.CurrentCultureIgnoreCase))
                {
                    WorkStationItems.Add(data);
                }
            }

            WorkStationItems.CanNotify = true;
        }

        private void FilterResultLevelItems(string key)
        {
            ResultLevelItems.CanNotify = false;

            ResultLevelItems.Clear();

            foreach (var data in _resultLevelList)
            {
                if (data.Contains(key, StringComparison.CurrentCultureIgnoreCase))
                {
                    ResultLevelItems.Add(data);
                }
            }

            ResultLevelItems.CanNotify = true;
        }
        #endregion

        #region 查询状态
        private SaveButtonState _queryButtonState = SaveButtonState.Default;
        public SaveButtonState QueryButtonState
        {
            get => _queryButtonState;
            set => this.RaiseAndSetIfChanged(ref _queryButtonState, value);
        }
        private SaveButtonState _exportButtonState = SaveButtonState.Default;
        public SaveButtonState ExportButtonState
        {
            get => _exportButtonState;
            set => this.RaiseAndSetIfChanged(ref _exportButtonState, value);
        }
        #endregion

        #region 分页相关
        public List<int> PageSizeSelected { get; } = new() { 10, 20, 50, 100 };
        private int _pageIndex = 1;
        public int PageIndex
        {
            get => _pageIndex;
            set => this.RaiseAndSetIfChanged(ref _pageIndex, value);
        }

        private int _pageSize = 20;
        public int PageSize
        {
            get => _pageSize;
            set
            {
                this.RaiseAndSetIfChanged(ref _pageSize, value);
                if (HistoryRecords.Count > 0)
                {
                    PageIndex = 1;
                    QueryCommand.Execute().Subscribe();
                }
            }
        }

        private int _totalPages = 0;
        public int TotalPages
        {
            get => _totalPages;
            set => this.RaiseAndSetIfChanged(ref _totalPages, value);
        }

        private int _totalCounts = 0;
        public int TotalCounts
        {
            get => _totalCounts;
            set => this.RaiseAndSetIfChanged(ref _totalCounts, value);
        }

        private bool _hasPreviousPage = false;
        public bool HasPreviousPage
        {
            get => _hasPreviousPage;
            set => this.RaiseAndSetIfChanged(ref _hasPreviousPage, value);
        }

        private bool _hasNextPage = false;
        public bool HasNextPage
        {
            get => _hasNextPage;
            set => this.RaiseAndSetIfChanged(ref _hasNextPage, value);
        }

        private ObservableCollection<HistoryRecord> _historyRecords = [];
        public ObservableCollection<HistoryRecord> HistoryRecords
        {
            get => _historyRecords;
            set => this.RaiseAndSetIfChanged(ref _historyRecords, value);
        }
        #endregion

        #region 导出相关
        private string _selectedExportFormat = "Zip";
        public string SelectedExportFormat
        {
            get => _selectedExportFormat;
            set => this.RaiseAndSetIfChanged(ref _selectedExportFormat, value);
        }

        private List<string> _exportFormats = ["Zip", "Csv", "Xlsx"];
        public List<string> ExportFormats
        {
            get => _exportFormats;
            set => this.RaiseAndSetIfChanged(ref _exportFormats, value);
        }

        #endregion

        #region 预览相关
        private RecordPreviewViewModel? _preview;
        public RecordPreviewViewModel? Preview
        {
            get => _preview;
            set => this.RaiseAndSetIfChanged(ref _preview, value);
        }

        private bool _isPreviewOpen = false;
        public bool IsPreviewOpen
        {
            get => _isPreviewOpen;
            set => this.RaiseAndSetIfChanged(ref _isPreviewOpen, value);
        }

        private IReadOnlySet<Guid> _recordIdsWithData = new HashSet<Guid>();
        public IReadOnlySet<Guid> RecordIdsWithData
        {
            get => _recordIdsWithData;
            set => this.RaiseAndSetIfChanged(ref _recordIdsWithData, value);
        }
        #endregion

        #region 命令
        public ReactiveCommand<RxVoid, RxVoid> QueryCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ResetCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> PreviousPageCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> NextPageCommand { get; }
        public ReactiveCommand<int, RxVoid> GoToPageCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ExportCommand { get; }
        public ReactiveCommand<HistoryRecord, RxVoid> OpenPreviewCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ClosePreviewCommand { get; }
        #endregion

        #region 按钮权限（响应式，随登录状态自动更新）
        private readonly ObservableAsPropertyHelper<bool> _canQuery;
        public bool CanQuery => _canQuery.Value;

        private readonly ObservableAsPropertyHelper<bool> _canReset;
        public bool CanReset => _canReset.Value;

        private readonly ObservableAsPropertyHelper<bool> _canExport;
        public bool CanExport => _canExport.Value;
        #endregion

        public RecordQueryViewModel(
            IHistoryRecordService historyRecordService,
            IPermissionService permissionService,
            INotificationService notification,
            IEnumerable<IExportFormatProvider> exportFormatProviders,
            ITestModuleRegistry? moduleRegistry = null)
        {
            _historyRecordService = historyRecordService;
            _notification = notification;
            _exportFormatProviders = exportFormatProviders as IReadOnlyList<IExportFormatProvider>
                ?? exportFormatProviders.ToList();
            _moduleRegistry = moduleRegistry;

            // 从注入的格式提供者动态生成导出格式列表
            if (_exportFormatProviders.Count > 0)
            {
                ExportFormats = _exportFormatProviders.Select(p => p.FormatId).ToList();
                SelectedExportFormat = ExportFormats[0];
            }

            // 初始化命令
            QueryCommand = ReactiveCommand.CreateFromTask(ExecuteQueryAsync);
            ResetCommand = ReactiveCommand.Create(ExecuteReset);
            PreviousPageCommand = ReactiveCommand.CreateFromTask(ExecutePreviousPageAsync);
            NextPageCommand = ReactiveCommand.CreateFromTask(ExecuteNextPageAsync);
            GoToPageCommand = ReactiveCommand.CreateFromTask<int>(ExecuteGoToPageAsync);
            ExportCommand = ReactiveCommand.CreateFromTask(ExecuteExportAsync);
            OpenPreviewCommand = ReactiveCommand.CreateFromTask<HistoryRecord>(OpenPreviewAsync);
            ClosePreviewCommand = ReactiveCommand.Create(ExecuteClosePreview);

            // 按钮权限（响应式，随登录状态自动更新）
            _canQuery = permissionService.ObservePermission(PermissionType.QueryButton)
                .ToProperty(this, x => x.CanQuery);
            _canReset = permissionService.ObservePermission(PermissionType.ResetButton)
                .ToProperty(this, x => x.CanReset);
            _canExport = permissionService.ObservePermission(PermissionType.ExportButton)
                .ToProperty(this, x => x.CanExport);

            // 语言切换重新查询更新列表数据（同时刷新模块筛选显示名；显示名随语言变，必须强制重建）
            LanguageChanged.Subscribe(unit =>
            {
                if (HistoryRecords.Count > 0)
                {
                    _ = ExecuteQueryAsync();
                }
                // 语言切换后模块显示名需重新解析
                _ = LoadFilterDataSourcesAsync(force: true);
            });

            // 筛选下拉数据源异步加载
            _ = LoadFilterDataSourcesAsync();
        }

        /// <summary>
        /// 加载筛选下拉数据源（模块 ID + 操作者名）。
        /// force=false 时先比对 distinct 快照，内容未变直接跳过：避免每次查询都重建集合把用户选中重置回「全部」；
        /// 新测试记录写入 ModuleId/OperatorName 后下一次查询即会自动补齐选项。
        /// </summary>
        private async Task LoadFilterDataSourcesAsync(bool force = false)
        {
            try
            {
                // 模块筛选：从数据库获取不重复的 ModuleId，通过 ITestModuleRegistry 解析显示名
                IReadOnlyList<string> moduleIds = await _historyRecordService.GetDistinctModuleIdsAsync();

                // 操作者筛选：从数据库获取不重复的 OperatorName
                IReadOnlyList<string> operatorNames = await _historyRecordService.GetDistinctOperatorNamesAsync();

                if (!force && moduleIds.SequenceEqual(_lastModuleIds) && operatorNames.SequenceEqual(_lastOperatorNames))
                {
                    return;
                }
                _lastModuleIds = moduleIds;
                _lastOperatorNames = operatorNames;

                // 记住当前选中，重建后若仍存在于新列表则恢复（选中项已不在库中时由 ComboBox 自动回退到「全部」）
                string? keepModuleId = SelectedModuleId;
                string? keepOperatorName = SelectedOperatorName;

                ModuleFilterItems.Clear();
                // 添加"全部"选项
                ModuleFilterItems.Add(new ModuleFilterItem(string.Empty, LanguageManager.Instance["RQW_AllTestResultsText"]));
                Dictionary<string, string> displayNames = new(StringComparer.Ordinal);
                foreach (string moduleId in moduleIds)
                {
                    string displayName = moduleId;
                    if (_moduleRegistry is not null)
                    {
                        ITestModuleDescriptor? descriptor = _moduleRegistry.Get(moduleId);
                        if (descriptor is not null)
                        {
                            displayName = LanguageManager.Instance[descriptor.DisplayNameKey] is string resolved && !string.IsNullOrEmpty(resolved)
                                ? resolved
                                : moduleId;
                        }
                    }
                    displayNames[moduleId] = displayName;
                    ModuleFilterItems.Add(new ModuleFilterItem(moduleId, displayName));
                }
                // 整体替换字典实例：触发属性变更，表格「测试类型」列 MultiBinding 随之重算
                ModuleDisplayNames = displayNames;

                OperatorNameFilterItems.Clear();
                OperatorNameFilterItems.Add(LanguageManager.Instance["RQW_AllTestResultsText"]);
                foreach (string name in operatorNames)
                {
                    OperatorNameFilterItems.Add(name);
                }

                if (!string.IsNullOrWhiteSpace(keepModuleId) && displayNames.ContainsKey(keepModuleId))
                {
                    SelectedModuleId = keepModuleId;
                }
                if (!string.IsNullOrWhiteSpace(keepOperatorName) && operatorNames.Contains(keepOperatorName))
                {
                    SelectedOperatorName = keepOperatorName;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"加载筛选数据源失败{LanguageManager.Instance["SY_Colon"]}{ex.Message}", category: LogCategory.Data);
            }
        }

        private async Task ExecuteQueryAsync()
        {
            try
            {
                // 设置按钮状态为查询中
                QueryButtonState = SaveButtonState.Saving;
                // 执行查询
                var result = await _historyRecordService.QueryPagedHistoryRecordsAsync(
                    PageIndex,
                    PageSize,
                    SerialNumber,
                    Result,
                    WorkStationNumber.Trim(),
                    ArchiveName.Trim(),
                    ResultLevel.Trim(),
                    StartTime,
                    EndTime,
                    moduleId: string.IsNullOrWhiteSpace(SelectedModuleId) ? null : SelectedModuleId,
                    operatorName: string.IsNullOrWhiteSpace(SelectedOperatorName) ? null : SelectedOperatorName
                );

                if (result.IsSuccess)
                {
                    // 更新结果
                    UpdatePaginationInfo(result.Data);

                    // 设置自动补全数据
                    //SetAutoCompleteData(result.Data);
                    // 将结果转换为ObservableCollection
                    HistoryRecords = new ObservableCollection<HistoryRecord>(result.Data);

                    // 刷新当前页记录的持久化数据标识（「有数据」预览指示列）
                    await RefreshRecordIdsWithDataAsync(result.Data);

                    // 新记录写入 ModuleId/OperatorName 后筛选选项随之补齐（内容未变时内部跳过，不重置用户选中）
                    await LoadFilterDataSourcesAsync();

                    // 查询成功，设置按钮状态为成功
                    //QueryButtonState = SaveButtonState.Success;
                }
                else
                {
                    AppLogger.Warn($"{LanguageManager.Instance["RQW_Query_FailedText"]}{LanguageManager.Instance["SY_Colon"]}{result.Message}", category: LogCategory.Data);
                    // 查询失败，设置按钮状态为失败
                    //QueryButtonState = SaveButtonState.Failed;
                }

            }
            catch (Exception ex)
            {
                // 处理异常，这里可以根据实际需求添加日志或通知用户
                AppLogger.Warn($"{LanguageManager.Instance["RQW_Query_FailedText"]}{LanguageManager.Instance["SY_Colon"]}{ex.Message}", category: LogCategory.Data);

                // 查询失败，设置按钮状态为失败
                //QueryButtonState = SaveButtonState.Failed;
            }
            finally
            {
                QueryButtonState = SaveButtonState.Default;
            }
        }

        private void SetAutoCompleteData(List<HistoryRecord> records)
        {
            _serialNumberList = records.Select(r => r.SerialNumber).Distinct().ToList();
            _workStationList = records.Select(r => r.WorkStationNumber).Distinct().ToList();
            _archiveNameList = records.Select(r => r.ArchiveName).Distinct().ToList();
            _resultLevelList = records.Select(r => r.ResultLevel).Distinct().ToList();
        }

        private void UpdatePaginationInfo(PaginatedList<HistoryRecord> paginatedList)
        {
            TotalPages = paginatedList.TotalPages;
            TotalCounts = paginatedList.TotalCounts;
            HasPreviousPage = paginatedList.HasPreviousPage;
            HasNextPage = paginatedList.HasNextPage;
        }

        private void ExecuteReset()
        {
            //SetAutoCompleteData([]);
            // 重置查询条件
            SerialNumber = string.Empty;
            Result = null;
            WorkStationNumber = string.Empty;
            ArchiveName = string.Empty;
            ResultLevel = string.Empty;
            SelectedModuleId = null;
            SelectedOperatorName = null;
            StartTime = null;
            EndTime = null;
            PageIndex = 1;
            TotalPages = 0;
            TotalCounts = 0;
            // 清空结果集
            HistoryRecords.Clear();
            RecordIdsWithData = new HashSet<Guid>();
        }

        // 阶段 4 D4b：翻页三个方法由 async void 收为 Task 并交给 CreateFromTask。
        // 旧写法把异步方法当 Action 绑定，命令立即空闲：IsExecuting 按不住，连点翻页会并发跑多个
        // ExecuteQueryAsync 相互覆盖 PageIndex 与结果集；而且异常不再进 ReactiveCommand 的 Caught 通道。
        private async Task ExecutePreviousPageAsync()
        {
            if (HasPreviousPage && PageIndex > 1)
            {
                PageIndex--;
                await ExecuteQueryAsync();
            }
        }

        private async Task ExecuteNextPageAsync()
        {
            if (HasNextPage && PageIndex < TotalPages)
            {
                PageIndex++;
                await ExecuteQueryAsync();
            }
        }

        private async Task ExecuteGoToPageAsync(int page)
        {
            if (page > 0 && page <= TotalPages)
            {
                PageIndex = page;
                await ExecuteQueryAsync();
            }
        }

        private async Task ExecuteExportAsync()
        {
            try
            {
                if (HistoryRecords.Count == 0)
                {
                    _notification.Warning(LanguageManager.Instance["RQW_NoDataToExportText"]);
                    return;
                }

                // 从动态注册的格式提供者中查找匹配项
                IExportFormatProvider? provider = _exportFormatProviders
                    .FirstOrDefault(p => p.FormatId.Equals(SelectedExportFormat, StringComparison.OrdinalIgnoreCase));
                if (provider is null)
                {
                    _notification.Warning($"{LanguageManager.Instance["RQW_Export_FailedText"]}: unknown format '{SelectedExportFormat}'");
                    return;
                }

                // 获取导出文件路径
                string fileExtension = SelectedExportFormat.ToLower();
                string defaultFileName = $"{LanguageManager.Instance["RQW_Export_DefaultFileNamePrefix"]}_{DateTime.Now:yyyyMMdd_HHmmssfff}.{fileExtension}";
                Microsoft.Win32.SaveFileDialog saveFileDialog = new()
                {
                    Filter = $"{SelectedExportFormat}{LanguageManager.Instance["RQW_Export_Filter_FileText"]} (*.{fileExtension})|*.{fileExtension}",
                    FileName = defaultFileName
                };

                if (saveFileDialog.ShowDialog() != true)
                {
                    return;
                }

                string filePath = saveFileDialog.FileName;
                ExportButtonState = SaveButtonState.Saving;
                var historyRecords = await _historyRecordService.QueryHistoryRecordsAsync(SerialNumber, Result, WorkStationNumber.Trim(), ArchiveName.Trim(), ResultLevel.Trim(), StartTime, EndTime, moduleId: string.IsNullOrWhiteSpace(SelectedModuleId) ? null : SelectedModuleId, operatorName: string.IsNullOrWhiteSpace(SelectedOperatorName) ? null : SelectedOperatorName);
                if (historyRecords.IsSuccess)
                {
                    ExportRequest request = new(filePath, historyRecords.Data, _historyRecordService);
                    IReadOnlyList<string> exportedPaths = await provider.ExportAsync(request);

                    ExportButtonState = SaveButtonState.Success;
                    _notification.Success(LanguageManager.Instance["RQW_Export_SuccessText"]);
                    AppLogger.Info($"{LanguageManager.Instance["RQW_Export_SuccessText"]}：{string.Join("; ", exportedPaths)}", category: LogCategory.Data);
                }
                else
                {
                    ExportButtonState = SaveButtonState.Failed;
                    AppLogger.Error($"{LanguageManager.Instance["RQW_Export_FailedText"]}: {historyRecords.Message}", historyRecords.Exception, category: LogCategory.Data);
                    _notification.Error(LanguageManager.Instance["RQW_Export_FailedText"]);
                }
            }
            catch (Exception ex)
            {
                // 导出落盘失败（磁盘满/文件占用/无权限等）→ 右下角粘滞卡片（非阻塞、不自动关闭）
                ExportButtonState = SaveButtonState.Failed;
                AppLogger.Error($"{LanguageManager.Instance["RQW_Export_FailedText"]}: {ex.Message}", ex, category: LogCategory.Data);
                FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
                _notification.RaiseCard(
                    key: "SAVE|EXPORT",
                    level: AppMessageLevel.Error,
                    title: LanguageManager.Instance["ALM_Card_FileSaveFailed_Title"],
                    message: LanguageManager.Instance["ALM_Card_ExportSaveFailed"]
                        + FileSaveExceptionClassifier.LocalizedMessage(kind),
                    ack: true,
                    sticky: true);
            }
        }

        #region 预览
        /// <summary>
        /// 刷新当前页记录的持久化数据标识集合（「有数据」预览指示列）
        /// </summary>
        private async Task RefreshRecordIdsWithDataAsync(IReadOnlyList<HistoryRecord> records)
        {
            if (records.Count == 0)
            {
                RecordIdsWithData = new HashSet<Guid>();
                return;
            }

            try
            {
                var ids = records.Select(r => r.HistoryRecordId).ToList();
                var result = await _historyRecordService.GetHistoryRecordDataIdsAsync(ids);
                RecordIdsWithData = result.IsSuccess && result.Data is not null
                    ? new HashSet<Guid>(result.Data)
                    : new HashSet<Guid>();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"{LanguageManager.Instance["RQW_Query_FailedText"]}{LanguageManager.Instance["SY_Colon"]}{ex.Message}", category: LogCategory.Data);
                RecordIdsWithData = new HashSet<Guid>();
            }
        }

        private void ExecuteClosePreview()
        {
            // 只翻开合布尔、不清 Preview：面板本体要把退场动画跑完才折叠，
            // 动画期间标题与页签仍需有内容可显示；下次打开会整体替换，不会把旧数据多留一个打开周期。
            IsPreviewOpen = false;
        }

        /// <summary>
        /// 打开记录预览：读取持久化数据行 → 反序列化 payload → 构建预览页签
        /// </summary>
        private async Task OpenPreviewAsync(HistoryRecord record)
        {
            try
            {
                var dataResult = await _historyRecordService.GetHistoryRecordDataAsync(record.HistoryRecordId);
                if (!dataResult.IsSuccess)
                {
                    AppLogger.Warn($"{LanguageManager.Instance["RQW_Preview_NoData"]}{LanguageManager.Instance["SY_Colon"]}{dataResult.Message}", category: LogCategory.Data);
                    _notification.Info(LanguageManager.Instance["RQW_Preview_NoData"]);
                    return;
                }

                if (dataResult.Data is null)
                {
                    _notification.Info(LanguageManager.Instance["RQW_Preview_NoData"]);
                    return;
                }

                HistoryRecordData data = dataResult.Data;

                // C5: 优先从文件读取 Payload/截图，回退内联字段
                string? resolvedPayloadJson = HistoryFileStorage.ResolvePayloadJson(data);
                bool hasPayloadJson = !string.IsNullOrWhiteSpace(resolvedPayloadJson);

                // 查询模块的自定义预览页签配置（null = 使用默认全量页签）
                IReadOnlyList<PreviewTabDescriptor>? modulePreviewTabs = null;
                if (_moduleRegistry is not null && !string.IsNullOrEmpty(record.ModuleId))
                {
                    ITestModuleDescriptor? module = _moduleRegistry.Get(record.ModuleId);
                    modulePreviewTabs = module?.PersistenceContribution?.PreviewTabs;
                }

                // payload 反序列化与预览页签构建均涉及大点数（格式化/对象分配），统一移出 UI 线程
                (PersistencePayload? payload, List<PreviewTabViewModel> tabs) = await Task.Run(() =>
                {
                    PersistencePayload? parsed = DeserializePayload(record, resolvedPayloadJson ?? string.Empty, data.PayloadVersion);
                    return (parsed, BuildPreviewTabs(parsed, data, modulePreviewTabs));
                });

                if (payload is null && hasPayloadJson)
                {
                    _notification.Warning(LanguageManager.Instance["RQW_Preview_PayloadInvalid"]);
                }

                Preview = new RecordPreviewViewModel
                {
                    Title = BuildPreviewTitle(record),
                    Tabs = tabs,
                    ChartImage = HistoryFileStorage.ResolveChartPng(data),
                    PanelImage = HistoryFileStorage.ResolvePanelPng(data),
                };
                IsPreviewOpen = true;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"{LanguageManager.Instance["RQW_Preview_PayloadInvalid"]}: {ex.Message}", ex, category: LogCategory.Data);
                _notification.Error(LanguageManager.Instance["RQW_Preview_PayloadInvalid"]);
            }
        }

        private static string BuildPreviewTitle(HistoryRecord record)
        {
            string time = record.RecordTime.ToString("yyyy-MM-dd HH:mm:ss");
            return string.IsNullOrWhiteSpace(record.SerialNumber)
                ? time
                : $"{record.SerialNumber}  {time}";
        }

        /// <summary>
        /// 构建预览页签：总览（始终）/曲线/点/数值/测试项（有内容时）/图像（有截图时）。
        /// 如果模块声明了自定义 PreviewTabs，则按声明过滤/替换页签集合；
        /// 未声明（null 或空）→ 使用默认全量页签。
        /// </summary>
        private static List<PreviewTabViewModel> BuildPreviewTabs(
            PersistencePayload? payload,
            HistoryRecordData data,
            IReadOnlyList<PreviewTabDescriptor>? modulePreviewTabs)
        {
            // 先构建默认全量页签
            List<PreviewTabViewModel> allTabs = BuildDefaultPreviewTabs(payload, data);

            // 模块未声明自定义页签 → 返回默认全量
            if (modulePreviewTabs is null || modulePreviewTabs.Count == 0)
            {
                return allTabs;
            }

            // 按模块声明过滤/排序页签
            HashSet<string> declaredKinds = new(modulePreviewTabs.Select(t => t.Kind), StringComparer.OrdinalIgnoreCase);
            List<PreviewTabViewModel> filtered = allTabs
                .Where(tab => declaredKinds.Contains(tab.Kind.ToString()))
                .ToList();

            // 按模块声明顺序排序（未声明的默认页签保持原序追加在后）
            HashSet<string> filteredKinds = new(filtered.Select(t => t.Kind.ToString()), StringComparer.OrdinalIgnoreCase);
            List<PreviewTabViewModel> ordered = [];
            foreach (PreviewTabDescriptor descriptor in modulePreviewTabs)
            {
                PreviewTabViewModel? existing = filtered.FirstOrDefault(t =>
                    t.Kind.ToString().Equals(descriptor.Kind, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    ordered.Add(existing);
                }
            }

            // 追加未在模块声明中提及但默认存在的页签（保持向后兼容）
            foreach (PreviewTabViewModel tab in filtered)
            {
                if (!ordered.Contains(tab))
                {
                    ordered.Add(tab);
                }
            }

            return ordered;
        }

        /// <summary>
        /// 构建默认全量预览页签：总览（始终）/曲线/点/数值/测试项（有内容时）/图像（有截图时）
        /// </summary>
        private static List<PreviewTabViewModel> BuildDefaultPreviewTabs(PersistencePayload? payload, HistoryRecordData data)
        {
            ILanguageProvider language = LanguageManager.Instance;
            List<PreviewTabViewModel> tabs = [];
            List<PersistenceEntry> entries = payload?.Entries ?? [];
            List<TestItemResult> itemResults = payload?.ItemResults ?? [];

            // 总览页签（始终存在）：曲线聚合渲染 + 测试项列表
            tabs.Add(new PreviewTabViewModel
            {
                Header = language["RQW_PreviewTab_Overview"],
                Kind = PreviewTabKind.Overview,
                Entries = entries.Where(e => e.Kind == DataKind.Curve && e.Curve is { IsEmpty: false }).ToList(),
                Items = itemResults,
            });

            // 曲线数据页签：文本在后台线程一次性构建（超限截断），UI 仅做一次文本框赋值
            List<PersistenceEntry> curveEntries = entries.Where(e => e.Kind == DataKind.Curve && e.Curve is not null).ToList();
            if (curveEntries.Count > 0)
            {
                tabs.Add(new PreviewTabViewModel
                {
                    Header = language["RQW_PreviewTab_Curve"],
                    Kind = PreviewTabKind.Curve,
                    Text = BuildCurvePreviewText(curveEntries),
                });
            }

            // 点数据页签：同曲线页签
            List<PersistenceEntry> pointEntries = entries.Where(e => e.Kind == DataKind.Points && e.Points is not null).ToList();
            if (pointEntries.Count > 0)
            {
                tabs.Add(new PreviewTabViewModel
                {
                    Header = language["RQW_PreviewTab_Points"],
                    Kind = PreviewTabKind.Points,
                    Text = BuildPointsPreviewText(pointEntries),
                });
            }

            // 数值数据页签：数值/字符串条目
            List<PersistenceEntry> valueEntries = entries.Where(e => e.Kind is DataKind.Value or DataKind.String).ToList();
            if (valueEntries.Count > 0)
            {
                tabs.Add(new PreviewTabViewModel
                {
                    Header = language["RQW_PreviewTab_Values"],
                    Kind = PreviewTabKind.Values,
                    Text = BuildValuesPreviewText(valueEntries),
                });
            }

            // 测试项页签：测试项全集
            if (itemResults.Count > 0)
            {
                tabs.Add(new PreviewTabViewModel
                {
                    Header = language["RQW_PreviewTab_Items"],
                    Kind = PreviewTabKind.Items,
                    Text = BuildItemsPreviewText(itemResults),
                });
            }

            // 图像存档页签：任一截图非空（C5: 优先从文件读取）
            byte[]? resolvedChart = HistoryFileStorage.ResolveChartPng(data);
            byte[]? resolvedPanel = HistoryFileStorage.ResolvePanelPng(data);
            if (resolvedChart is not null || resolvedPanel is not null)
            {
                tabs.Add(new PreviewTabViewModel
                {
                    Header = language["RQW_PreviewTab_Images"],
                    Kind = PreviewTabKind.Images,
                    ChartImage = resolvedChart,
                    PanelImage = resolvedPanel,
                });
            }

            return tabs;
        }

        /// <summary>
        /// 测试项结果文本：未判定/未测试显示 "N/A"，判定后恒显常量 OK/NG（与主页口径一致，与语言无关）
        /// </summary>
        private static string BuildItemResultText(TestItemResult item)
        {
            if (!item.IsJudged)
            {
                return "N/A";
            }

            return item.IsOk ? "OK" : "NG";
        }

        /// <summary>预览数据页签显示行数上限：文本框渲染开销随字符量增长，超限截断（完整数据走导出）</summary>
        private const int PreviewTextMaxRows = 20000;

        /// <summary>预览文本字符预算：多列曲线文本行宽随曲线数增长，按预算缩减显示行数控制文本框渲染量</summary>
        private const int PreviewTextCharBudget = 1_000_000;

        /// <summary>曲线数据页签列宽（按显示宽度计）：每条曲线的 X/Y 两列均按此宽度对齐</summary>
        private const int PreviewCurveColumnWidth = 18;

        private static string FormatDouble(double? value)
        {
            return value?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty;
        }

        /// <summary>
        /// 构建曲线数据页签文本：多曲线并排列块展示——第 i 条曲线占「名称.X」「名称.Y」两列，
        /// 数据自列头行向下，长度不足空置（对齐「数据图片合成」xlsx 曲线区布局）；
        /// 行宽随曲线数增长，按字符预算缩减显示行数，超限截断并提示。
        /// </summary>
        private static string BuildCurvePreviewText(List<PersistenceEntry> curveEntries)
        {
            int totalRows = curveEntries.Max(entry => entry.Curve!.Count);
            int lineWidth = curveEntries.Count * 2 * PreviewCurveColumnWidth;
            int rowLimit = Math.Clamp(PreviewTextCharBudget / Math.Max(lineWidth, 1), 1000, PreviewTextMaxRows);
            int shownRows = Math.Min(totalRows, rowLimit);

            // 容量预估：列头行 + 数据行（每行行宽 + 换行符）
            StringBuilder builder = new((shownRows + 1) * (lineWidth + 1));
            StringBuilder line = new(lineWidth + 16);

            // 列头行：{名称}.X / {名称}.Y 与数据行同宽对齐
            foreach (PersistenceEntry entry in curveEntries)
            {
                AppendPaddedCell(line, $"{entry.SourceName}.X", PreviewCurveColumnWidth, truncate: true);
                AppendPaddedCell(line, $"{entry.SourceName}.Y", PreviewCurveColumnWidth, truncate: true);
            }

            AppendLineAndClear(builder, line);

            for (int rowIndex = 0; rowIndex < shownRows; rowIndex++)
            {
                foreach (PersistenceEntry entry in curveEntries)
                {
                    CurveData curve = entry.Curve!;
                    if (rowIndex < curve.Count)
                    {
                        AppendPaddedCell(line, FormatDouble(curve.X[rowIndex]), PreviewCurveColumnWidth, truncate: false);
                        AppendPaddedCell(line, FormatDouble(curve.Y[rowIndex]), PreviewCurveColumnWidth, truncate: false);
                    }
                    else
                    {
                        // 短曲线该行空置（对齐合成文件规则：长度不足空置）
                        line.Append(' ', 2 * PreviewCurveColumnWidth);
                    }
                }

                AppendLineAndClear(builder, line);
            }

            AppendPreviewTruncatedNote(builder, totalRows, shownRows);
            return builder.ToString();
        }

        /// <summary>构建点数据页签文本：多来源按序拼接（段头 + “时间, X, Y”逐点行），超限截断并提示</summary>
        private static string BuildPointsPreviewText(List<PersistenceEntry> pointEntries)
        {
            int total = pointEntries.Sum(entry => entry.Points!.Count);
            StringBuilder builder = new(Math.Min(total, PreviewTextMaxRows) * 24);
            int written = 0;
            foreach (PersistenceEntry entry in pointEntries)
            {
                IReadOnlyList<CurvePoint> points = entry.Points!;
                AppendSegmentHeader(builder, entry.SourceName, points.Count);
                for (int i = 0; i < points.Count && written < PreviewTextMaxRows; i++, written++)
                {
                    CurvePoint point = points[i];
                    builder.Append(FormatDouble(point.Time)).Append(", ")
                           .Append(FormatDouble(point.X)).Append(", ")
                           .AppendLine(FormatDouble(point.Y));
                }

                if (written >= PreviewTextMaxRows)
                {
                    break;
                }
            }

            AppendPreviewTruncatedNote(builder, total, written);
            return builder.ToString();
        }

        /// <summary>构建数值数据页签文本：每行“名称: 值”</summary>
        private static string BuildValuesPreviewText(List<PersistenceEntry> valueEntries)
        {
            StringBuilder builder = new(valueEntries.Count * 32);
            foreach (PersistenceEntry entry in valueEntries)
            {
                builder.Append(entry.SourceName).Append(": ")
                       .AppendLine(entry.Kind == DataKind.Value ? FormatDouble(entry.Value) : entry.StringValue ?? string.Empty);
            }

            return builder.ToString();
        }

        /// <summary>
        /// 构建测试项页签文本：每行“名称: 主值段  X 段, Y 段  [等级] 结果”。
        /// 主值/X/Y 带字段标签时显示“标签=值”（如“泄漏电流(mA)=0.002  电压(kV)=4.382”），
        /// 无标签回退“X=/Y=”；X/Y 仅在确有值时输出（避免“X=, Y=”空段）；
        /// 测试项数值走 shortest round-trip（保仪表科学计数法原始精度，不吞小数位）。
        /// </summary>
        private static string BuildItemsPreviewText(List<TestItemResult> itemResults)
        {
            StringBuilder builder = new(itemResults.Count * 64);
            foreach (TestItemResult item in itemResults)
            {
                builder.Append(item.ItemName).Append(": ")
                       .Append(BuildItemValueSegment(item));
                if (item.XValue is double x)
                {
                    builder.Append("  ").Append(BuildAxisValueSegment(item.XLabel, "X", x));
                }
                if (item.YValue is double y)
                {
                    // 两轴同在时保持原“, Y=”衔接（不改动点类项的既有观感）；仅 Y 有值时独立成段
                    builder.Append(item.XValue.HasValue ? ", " : "  ")
                           .Append(BuildAxisValueSegment(item.YLabel, "Y", y));
                }
                if (!string.IsNullOrEmpty(item.Level))
                {
                    builder.Append("  [").Append(item.Level).Append(']');
                }

                builder.Append("  ").AppendLine(BuildItemResultText(item));
            }

            return builder.ToString();
        }

        /// <summary>测试项主值段：字符串项用原文；带标签显示“标签=值”（如泄漏电流(mA)=0.002），无标签仅值</summary>
        private static string BuildItemValueSegment(TestItemResult item)
        {
            if (!string.IsNullOrEmpty(item.StringValue))
            {
                return item.StringValue;
            }
            if (!item.Value.HasValue)
            {
                return string.Empty;
            }

            string value = FormatItemValue(item.Value.Value);
            return string.IsNullOrEmpty(item.ValueLabel) ? value : $"{item.ValueLabel}={value}";
        }

        /// <summary>坐标轴值段：有标签优先“标签=值”（如电压(kV)=4.382），无标签回退“X=值”/“Y=值”</summary>
        private static string BuildAxisValueSegment(string? label, string fallbackLabel, double value)
            => $"{(string.IsNullOrEmpty(label) ? fallbackLabel : label)}={FormatItemValue(value)}";

        /// <summary>
        /// 测试项数值格式化：shortest round-trip（InvariantCulture）——保仪表科学计数法
        /// 原始精度（可达小数点后 8 位以上）不吞数据；曲线/点等表格文本仍用 <see cref="FormatDouble"/>。
        /// </summary>
        private static string FormatItemValue(double value)
            => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>段头：多段数据拼接的分隔行（“# 名称 (点数)”）</summary>
        private static void AppendSegmentHeader(StringBuilder builder, string sourceName, int count)
        {
            builder.Append("# ").Append(sourceName).Append(" (").Append(count).AppendLine(")");
        }

        /// <summary>行尾裁剪空白后追加到主文本并换行（清空行缓冲复用，避免行尾多余空白）</summary>
        private static void AppendLineAndClear(StringBuilder builder, StringBuilder line)
        {
            int length = line.Length;
            while (length > 0 && line[length - 1] == ' ')
            {
                length--;
            }

            builder.Append(line, 0, length).AppendLine();
            line.Clear();
        }

        /// <summary>
        /// 追加单元格文本并按列宽右补空格对齐（等宽字体按显示宽度估算）；
        /// 列头（truncate=true）超宽截断加省略号，数据值（truncate=false）超宽原样输出不丢数据。
        /// </summary>
        private static void AppendPaddedCell(StringBuilder builder, string text, int width, bool truncate)
        {
            if (truncate && GetDisplayWidth(text) > width)
            {
                text = TruncateToDisplayWidth(text, Math.Max(1, width - 1)) + "…";
            }

            builder.Append(text);
            int padding = width - GetDisplayWidth(text);
            if (padding > 0)
            {
                builder.Append(' ', padding);
            }
        }

        /// <summary>文本显示宽度估算：等宽字体下中日韩字符约占 2 倍 Latin 宽度（用于列对齐）</summary>
        private static int GetDisplayWidth(string text)
        {
            int width = 0;
            foreach (char c in text)
            {
                width += c >= '\u2E80' ? 2 : 1;
            }

            return width;
        }

        /// <summary>按显示宽度截断文本（不拆分字符，结果显示宽度不超过上限）</summary>
        private static string TruncateToDisplayWidth(string text, int maxWidth)
        {
            int width = 0;
            for (int i = 0; i < text.Length; i++)
            {
                int charWidth = text[i] >= '\u2E80' ? 2 : 1;
                if (width + charWidth > maxWidth)
                {
                    return text[..i];
                }

                width += charWidth;
            }

            return text;
        }

        /// <summary>截断提示：行数超限时在文本末尾注明总行数与实际显示行数（本地化文案）</summary>
        private static void AppendPreviewTruncatedNote(StringBuilder builder, int total, int written)
        {
            if (written < total)
            {
                builder.AppendLine()
                       .AppendLine(string.Format(LanguageManager.Instance["RQW_Preview_TextTruncated"], total, written));
            }
        }
        #endregion

        #region 辅助方法
        /// <summary>
        /// 反序列化持久化载荷：按 <paramref name="payloadVersion"/> 分支解码（H7-B：1=Newtonsoft、≥２=STJ，见 <see cref="PersistencePayloadCodec"/>）；
        /// JSON 为空或解析失败返回 null（失败仅记日志，由调用方决定提示）
        /// </summary>
        private static PersistencePayload? DeserializePayload(HistoryRecord record, string payloadJson, int payloadVersion)
        {
            if (string.IsNullOrWhiteSpace(payloadJson))
            {
                return null;
            }

            try
            {
                return PersistencePayloadCodec.Deserialize(payloadJson, payloadVersion);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"{LanguageManager.Instance["RQW_Preview_PayloadInvalid"]}({record.SerialNumber}){LanguageManager.Instance["SY_Colon"]}{ex.Message}", category: LogCategory.Data);
                return null;
            }
        }
        #endregion
    }
}
