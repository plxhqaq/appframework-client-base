using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Legacy;
using AppFramework.Data.Processing.Models;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 数据链创建向导 VM（表格模式）：表格（测试项 / 计算项）→ 一键生成数据链图。
    ///
    /// 口径：
    /// ① 表格是唯一入口，不再分步创建（分步容易漏接/接错，也承载不了成批的测试项）；
    ///    导入老程序档案是**可选**能力——不导入也能直接新增行手工填写，此时不生成滤波节点；
    /// ② 老档案的滤波是**档案级参数**（SmoothFilter*），新 app 的 FilterSettings 已废弃、滤波只能存在于数据链中，
    ///    因此导入时必须为每个被用到的数据源各生成一个滤波节点——这由 <see cref="GraphTableConverter"/> 负责，
    ///    本 VM 只透传参数并在顶部显示摘要；
    /// ③ 生成前先跑转换器体检 + <see cref="GraphValidator.ValidateDetailed"/> 自检，任何 Error 都只提示、不落图；
    /// ④ 落图是「整图替换」，旧图经 <see cref="GraphEditorViewModel.ReplaceGraph"/> 入撤销栈，可一步回退。
    ///
    /// 依 R1：这是共享数据链编辑器的呈现/编排逻辑，不触碰任何模块测试状态。
    /// </summary>
    public sealed class GraphCreationWizardViewModel : ViewModelBase
    {
        private const string DiagnosticKeyPrefix = "GCW_Diag_";
        private const string CalcTypeKeyPrefix = "GCW_CalcType_";

        private readonly GraphEditorViewModel _owner;

        /// <summary>当前档案的表格文档（导入时构建；生成时用表格现值覆盖其行集合）</summary>
        private GraphTableDocument? _table;

        /// <summary>自动命名写名称时置位，避免把「系统命名」误判成用户手改</summary>
        private bool _isApplyingAutoName;

        /// <summary>表格自载入以来被用户改过（换档案 / 重导会丢掉这些改动，需先确认）</summary>
        private bool _isTableDirty;

        /// <summary>装载档案期间抑制脏标记（按档案重建行不是用户改动）</summary>
        private bool _suppressTableDirty;

        /// <summary>选文件回调（窗口赋值：VM 不引用 Microsoft.Win32）</summary>
        public Func<string?>? PickArchiveFile { get; set; }

        /// <summary>整图替换确认回调（窗口赋值：YesNo 对话框；返回 true 才落图）</summary>
        public Func<string, bool>? ConfirmReplace { get; set; }

        /// <summary>
        /// 切换 / 重新导入档案前「放弃表格改动」确认回调（窗口赋值：YesNo 对话框；返回 true 才继续）。
        /// 表格改动不跨档案保留，切档即重建；无改动或无回调时直接放行。
        /// </summary>
        public Func<string, bool>? ConfirmDiscard { get; set; }

        /// <summary>关闭窗口回调（生成成功/取消时触发，VM 不引用 View 类型）</summary>
        public Action? CloseAction { get; set; }

        // ===== 档案 =====

        /// <summary>解析出的全部档案（导出文件为数组时供顶部下拉切换）</summary>
        public ObservableCollection<LegacyArchiveDocument> Archives { get; } = [];

        private string _sourcePath = string.Empty;
        /// <summary>已导入文件的完整路径（只读展示；空 = 尚未导入）</summary>
        public string SourcePath
        {
            get => _sourcePath;
            private set
            {
                _sourcePath = value ?? string.Empty;
                this.RaisePropertyChanged(nameof(SourcePath));
                this.RaisePropertyChanged(nameof(HasSource));
            }
        }

        /// <summary>已导入文件（驱动路径框空态提示）</summary>
        public bool HasSource => _sourcePath.Length > 0;

        /// <summary>已有档案可选</summary>
        public bool HasArchives => Archives.Count > 0;

        /// <summary>
        /// 档案选择行是否显示：导入成功后恒显示（单档案也给出一行，让用户确知当前用的是哪一个）；
        /// 手工填表模式下没有选中档案，整行隐藏。
        /// </summary>
        public bool ShowArchiveSelector => Archives.Count > 0;

        private LegacyArchiveDocument? _selectedArchive;
        /// <summary>
        /// 当前档案（切换即重建表格：表格内的改动不跨档案保留）。
        /// 已有改动时先走 <see cref="ConfirmDiscard"/> 确认，取消则把下拉选中回退到原档案。
        /// </summary>
        public LegacyArchiveDocument? SelectedArchive
        {
            get => _selectedArchive;
            set
            {
                if (ReferenceEquals(_selectedArchive, value))
                {
                    return;
                }

                // 切到另一个档案 = 按新档案重建表格：有改动先确认；取消就让控件回读旧值（选择器回到原档案）
                if (value is not null && !ConfirmDiscardTableEdits())
                {
                    this.RaisePropertyChanged(nameof(SelectedArchive));
                    return;
                }

                this.RaiseAndSetIfChanged(ref _selectedArchive, value);
                LoadArchive(value);
            }
        }

        private string _filterSummary = string.Empty;
        /// <summary>档案级滤波摘要（含「无滤波」与「生成几个滤波节点」的说明）</summary>
        public string FilterSummary
        {
            get => _filterSummary;
            private set => this.RaiseAndSetIfChanged(ref _filterSummary, value);
        }

        // ===== 表格 =====

        /// <summary>测试项行（可编辑：类型/区间/K/B/判定/显示/启用；分级只在节点编辑窗改）</summary>
        public ObservableCollection<GraphTableTestItemRow> TestItems { get; } = [];

        /// <summary>计算项行（v1 只读：随档案导入，生成时按当前 K/B 重算表达式）</summary>
        public ObservableCollection<GraphTableCalculationRow> Calculations { get; } = [];

        /// <summary>测试类型下拉选项（0 = 未选择，其后为扭力工程支持的 28 种）</summary>
        public IReadOnlyList<GraphWizardTestTypeOption> TestTypeOptions { get; }

        /// <summary>计算类型下拉选项（恒有默认 0 = 自定义表达式，故无「未选择」兜底项）</summary>
        public IReadOnlyList<GraphWizardCalcTypeOption> CalcTypeOptions { get; }

        private GraphTableTestItemRow? _selectedRow;
        /// <summary>测试项页签当前选中行（删除用）</summary>
        public GraphTableTestItemRow? SelectedRow
        {
            get => _selectedRow;
            set => this.RaiseAndSetIfChanged(ref _selectedRow, value);
        }

        private GraphTableCalculationRow? _selectedCalculation;
        /// <summary>计算项页签当前选中行（删除用）</summary>
        public GraphTableCalculationRow? SelectedCalculation
        {
            get => _selectedCalculation;
            set => this.RaiseAndSetIfChanged(ref _selectedCalculation, value);
        }

        /// <summary>表格里还有可生成的行</summary>
        public bool HasRows => TestItems.Count > 0 || Calculations.Count > 0;

        /// <summary>测试项页签是否有行（空态提示按页签各自判，不共用 HasRows）</summary>
        public bool HasTestItems => TestItems.Count > 0;

        /// <summary>计算项页签是否有行</summary>
        public bool HasCalculations => Calculations.Count > 0;

        /// <summary>测试项页签标题（带行数；0 行时也要显示，所以不复用 HasRows）</summary>
        public string TestItemsHeader => FormatTabHeader("GCW_TabTestItems", TestItems.Count);

        /// <summary>计算项页签标题（带行数）</summary>
        public string CalculationsHeader => FormatTabHeader("GCW_TabCalculations", Calculations.Count);

        // ===== 诊断与摘要 =====

        /// <summary>诊断区（导入 + 生成体检合并展示；Error 红、Warning 黄、Info 灰）</summary>
        public ObservableCollection<GraphWizardDiagnosticItem> Diagnostics { get; } = [];

        /// <summary>诊断计数摘要（错误 / 警告 / 提示）：诊断区标题右侧展示，让用户一眼看出是否阻断生成</summary>
        public string DiagnosticsCountText
        {
            get
            {
                int errors = Diagnostics.Count(item => item.Severity == GraphTableSeverity.Error);
                int warnings = Diagnostics.Count(item => item.Severity == GraphTableSeverity.Warning);
                return string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["GCW_DiagnosticsCount"],
                    errors,
                    warnings,
                    Diagnostics.Count - errors - warnings);
            }
        }

        private string _generateSummary = string.Empty;
        /// <summary>生成摘要（各类节点计数；未生成时为空）</summary>
        public string GenerateSummary
        {
            get => _generateSummary;
            private set => this.RaiseAndSetIfChanged(ref _generateSummary, value);
        }

        private string _noticeText = string.Empty;
        /// <summary>顶部提示 / 错误文本（本地化；空 = 无提示）</summary>
        public string NoticeText
        {
            get => _noticeText;
            private set
            {
                _noticeText = value ?? string.Empty;
                this.RaisePropertyChanged(nameof(NoticeText));
                this.RaisePropertyChanged(nameof(HasNotice));
            }
        }

        public bool HasNotice => _noticeText.Length > 0;

        // ===== 命令 =====

        /// <summary>导入老程序档案（文件选择交给 View）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ImportCommand { get; }

        /// <summary>表格新增一行测试项（默认「未选择测试类型」，生成时跳过并诊断）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddTestItemCommand { get; }

        /// <summary>删除当前选中的测试项行</summary>
        public ReactiveCommand<RxVoid, RxVoid> RemoveTestItemCommand { get; }

        /// <summary>打开力矩范围可视化编辑器（双击范围单元格 / 单元格内按钮共用）</summary>
        public ReactiveCommand<GraphTableTestItemRow, RxVoid> EditTorqueRangeCommand { get; }

        /// <summary>打开角度范围可视化编辑器（同上）</summary>
        public ReactiveCommand<GraphTableTestItemRow, RxVoid> EditAngleRangeCommand { get; }

        /// <summary>表格新增一行计算项（默认自定义表达式，生成时按当前行值重建）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddCalculationCommand { get; }

        /// <summary>删除当前选中的计算项行</summary>
        public ReactiveCommand<RxVoid, RxVoid> RemoveCalculationCommand { get; }

        /// <summary>打开计算项表达式可视化编辑器（单元格内按钮 / 双击共用）</summary>
        public ReactiveCommand<GraphTableCalculationRow, RxVoid> EditCalculationExpressionCommand { get; }

        /// <summary>打开计算项「选取范围」可视化编辑器（双击范围单元格 / 单元格内按钮共用，与测试项范围列同口径）</summary>
        public ReactiveCommand<GraphTableCalculationRow, RxVoid> EditSelectRangeCommand { get; }

        /// <summary>打开计算项「判定范围」可视化编辑器（同上）</summary>
        public ReactiveCommand<GraphTableCalculationRow, RxVoid> EditJudgeRangeCommand { get; }

        /// <summary>生成并替换当前数据链（有 Error 只提示不落图）</summary>
        public ReactiveCommand<RxVoid, RxVoid> GenerateCommand { get; }

        /// <summary>预检：按当前表格跑一遍转换，只刷新诊断与摘要，不动图</summary>
        public ReactiveCommand<RxVoid, RxVoid> RefreshDiagnosticsCommand { get; }

        /// <summary>取消（直接关窗，不改动图）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }

        public GraphCreationWizardViewModel(GraphEditorViewModel owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));

            List<GraphWizardTestTypeOption> options =
            [
                new GraphWizardTestTypeOption { Code = 0, Display = LanguageManager.Instance["GCW_TypeUnselected"] }
            ];
            if (LegacyTypeMapping is { } mapping)
            {
                foreach (LegacyTestTypeInfo info in mapping.All)
                {
                    options.Add(new GraphWizardTestTypeOption { Code = info.Code, Display = DescribeTestType(info) });
                }
            }

            TestTypeOptions = options;

            List<GraphWizardCalcTypeOption> calcOptions = [];
            foreach (LegacyCalculationTypeInfo info in LegacyCalculationTypeCatalog.All)
            {
                calcOptions.Add(new GraphWizardCalcTypeOption { Code = info.Code, Display = DescribeCalcType(info.Code) });
            }
            CalcTypeOptions = calcOptions;

            FilterSummary = LanguageManager.Instance["GCW_ManualFilter"];

            // 空态、页签计数、诊断计数都是从集合派生的：订阅一次，新增/删除行、重载档案、刷诊断都自动同步；
            // 测试项与计算项分别逐行订阅：类型变化与手改名称要即时驱动自动命名
            TestItems.CollectionChanged += OnTestItemsChanged;
            Calculations.CollectionChanged += OnCalcItemsChanged;
            Diagnostics.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(DiagnosticsCountText));

            ImportCommand = ReactiveCommand.Create(Import);
            AddTestItemCommand = ReactiveCommand.Create(AddTestItem);
            RemoveTestItemCommand = ReactiveCommand.Create(RemoveTestItem);
            EditTorqueRangeCommand = ReactiveCommand.Create<GraphTableTestItemRow>(row => EditTestItemRange(row, isTorque: true));
            EditAngleRangeCommand = ReactiveCommand.Create<GraphTableTestItemRow>(row => EditTestItemRange(row, isTorque: false));
            AddCalculationCommand = ReactiveCommand.Create(AddCalculation);
            RemoveCalculationCommand = ReactiveCommand.Create(RemoveCalculation);
            EditCalculationExpressionCommand = ReactiveCommand.Create<GraphTableCalculationRow>(EditCalculationExpression);
            EditSelectRangeCommand = ReactiveCommand.Create<GraphTableCalculationRow>(row => EditCalculationRange(row, isSelect: true));
            EditJudgeRangeCommand = ReactiveCommand.Create<GraphTableCalculationRow>(row => EditCalculationRange(row, isSelect: false));
            GenerateCommand = ReactiveCommand.Create(Generate);
            RefreshDiagnosticsCommand = ReactiveCommand.Create(RefreshDiagnostics);
            CancelCommand = ReactiveCommand.Create(() => CloseAction?.Invoke());

            // 模块未声明老档案测试类型映射：一进来就提示（导入/新增测试项/生成三处也会拒绝）
            NoticeText = LegacyTypeMapping is null ? MissingMappingNotice : string.Empty;
        }

        #region 导入与表格装载

        private void Import()
        {
            // 未声明映射：连文件选择都不弹——否则用户选完文件才被告知无法解码，徒增挫败
            if (LegacyTypeMapping is null)
            {
                NoticeText = MissingMappingNotice;
                return;
            }

            string? path = PickArchiveFile?.Invoke();
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            // 重新导入同样会整表重建：当前表格有改动先确认（用户取消则连文件都不读）
            if (!ConfirmDiscardTableEdits())
            {
                return;
            }

            LegacyImportResult result = LegacyArchiveImporter.LoadFromFile(path);
            Archives.Clear();
            SourcePath = path;

            if (result.HasErrors || result.Archives.Count == 0)
            {
                SelectedArchive = null;
                Diagnostics.Clear();
                AppendDiagnostics(result.Diagnostics);
                NoticeText = LanguageManager.Instance["GCW_ImportFailed"];
                RaiseArchiveFlags();
                return;
            }

            foreach (LegacyArchiveDocument archive in result.Archives)
            {
                Archives.Add(archive);
            }

            NoticeText = string.Empty;
            RaiseArchiveFlags();
            SelectedArchive = Archives[0];
        }

        private void RaiseArchiveFlags()
        {
            this.RaisePropertyChanged(nameof(HasArchives));
            this.RaisePropertyChanged(nameof(ShowArchiveSelector));
        }

        /// <summary>把一个档案装进表格（表格是档案的投影，切换档案等于重新导入）</summary>
        private void LoadArchive(LegacyArchiveDocument? archive)
        {
            // 按档案重建行不是用户改动：装载期间抑制脏标记，装载完清脏
            _suppressTableDirty = true;
            try
            {
                TestItems.Clear();
                Calculations.Clear();
                Diagnostics.Clear();
                SelectedRow = null;
                SelectedCalculation = null;
                GenerateSummary = string.Empty;
                NoticeText = LegacyTypeMapping is null ? MissingMappingNotice : string.Empty;

                if (archive is null || LegacyTypeMapping is not { } mapping)
                {
                    _table = null;
                    // 手工模式：没有档案级滤波，生成时不会造滤波节点（需要滤波可在画布上手动加输入适配器）
                    FilterSummary = LanguageManager.Instance["GCW_ManualFilter"];
                    return;
                }

                _table = LegacyArchiveTableBuilder.Build(archive, mapping);
                foreach (GraphTableTestItemRow row in _table.TestItems)
                {
                    TestItems.Add(row);
                }
                foreach (GraphTableCalculationRow row in _table.Calculations)
                {
                    Calculations.Add(row);
                }

                FilterSummary = DescribeFilter(archive.Filter);
                AppendDiagnostics(_table.Diagnostics);

                // 导入数据链的同时同步老档案测试参数：具备段编辑器的模块（扭力/虚位）直接写入「测试参数」页，
                // 保存档案时一起落盘；模块不支持时只建数据链，不提示。
                if (_owner.ImportLegacyTestParameters is { } import && import(archive.TestParameters))
                {
                    NoticeText = LanguageManager.Instance["GCW_ParametersImported"];
                }
            }
            finally
            {
                _suppressTableDirty = false;
                _isTableDirty = false;
            }
        }

        /// <summary>标记表格有改动（只在用户编辑时调用，装载期间被抑制）。</summary>
        private void MarkTableDirty()
        {
            if (!_suppressTableDirty)
            {
                _isTableDirty = true;
            }
        }

        /// <summary>
        /// 表格有未保留的改动时确认放弃：无改动、或视图未挂确认回调（如设计期）都直接放行。
        /// </summary>
        private bool ConfirmDiscardTableEdits()
            => !_isTableDirty
                || ConfirmDiscard is null
                || ConfirmDiscard(LanguageManager.Instance["GCW_SwitchDiscardConfirm"]);

        private void OnRowsChanged()
        {
            this.RaisePropertyChanged(nameof(HasRows));
            this.RaisePropertyChanged(nameof(HasTestItems));
            this.RaisePropertyChanged(nameof(HasCalculations));
            this.RaisePropertyChanged(nameof(TestItemsHeader));
            this.RaisePropertyChanged(nameof(CalculationsHeader));
        }

        /// <summary>测试项集合变化：派生计数刷新 + 逐行订阅变化 + 按类型重排自动名称。</summary>
        private void OnTestItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            MarkTableDirty();

            if (e.OldItems is not null)
            {
                foreach (GraphTableTestItemRow row in e.OldItems.OfType<GraphTableTestItemRow>())
                {
                    row.PropertyChanged -= OnTestItemPropertyChanged;
                }
            }

            if (e.NewItems is not null)
            {
                foreach (GraphTableTestItemRow row in e.NewItems.OfType<GraphTableTestItemRow>())
                {
                    row.PropertyChanged += OnTestItemPropertyChanged;
                }
            }

            OnRowsChanged();
            ApplyAutoNames();
        }

        private void OnTestItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not GraphTableTestItemRow row)
            {
                return;
            }

            MarkTableDirty();

            switch (e.PropertyName)
            {
                case nameof(GraphTableTestItemRow.TestTypeCode):
                    // 选了/换了类型：仍属自动命名的行跟着换类型名；手改过名称的行保留用户写法
                    ApplyAutoNames();
                    break;
                case nameof(GraphTableTestItemRow.Name) when !_isApplyingAutoName:
                    // 用户手改过名称：退出自动命名，之后再改类型/增删行都不再覆写
                    // （不在清空时重新接管：单元格逐字更新，归零会立刻被填回，用户永远删不掉）
                    row.IsAutoName = false;
                    break;
            }
        }

        /// <summary>
        /// 自动命名：名称为自动生成的行按「类型本地化名 + 该类型内的顺序号」重排
        /// （如「去程 Y 最大值 1」「去程 Y 最大值 2」）。
        /// 未选类型的行保持原样（生成时按不支持类型诊断跳过），导入/手改名称的行一律不动。
        /// </summary>
        private void ApplyAutoNames()
        {
            if (_isApplyingAutoName)
            {
                return;
            }

            Dictionary<int, int> counters = [];
            _isApplyingAutoName = true;
            try
            {
                foreach (GraphTableTestItemRow row in TestItems)
                {
                    if (row.TestTypeCode <= 0 || !row.IsAutoName)
                    {
                        continue;
                    }

                    int index = counters.TryGetValue(row.TestTypeCode, out int used) ? used + 1 : 1;
                    counters[row.TestTypeCode] = index;
                    row.Name = $"{TestTypeName(row.TestTypeInfo)} {index}";
                }
            }
            finally
            {
                _isApplyingAutoName = false;
            }
        }

        /// <summary>
        /// 本向导使用的测试类型映射表：随档案所属测试模块走（扭力/虚位在 20-31 段编号重叠但
        /// 语义不同，取错表会把回程项翻到去程段）。<b>null = 模块未声明</b>，此时拒绝导入/新增测试项/生成，
        /// 而不是静默按扭力表解码——那会在现场变成“类型选对了但结果对不上”的隐式错误。
        /// 手工建表（未导入档案）也取同一张表，保证下拉候选、表格曲线列、生成阶段三处口径一致。
        /// </summary>
        private LegacyTestTypeMapping? LegacyTypeMapping => _owner.LegacyImportMapping;

        /// <summary>模块未声明老档案测试类型映射时的统一提示文案。</summary>
        private static string MissingMappingNotice => LanguageManager.Instance["GCW_NoLegacyMapping"];

        /// <summary>类型本地化名（不带码前缀；缺键回退「不支持的测试类型」）。</summary>
        private static string TestTypeName(LegacyTestTypeInfo? info)
            => info is null
                ? LanguageManager.Instance["GCW_TypeUnselected"]
                : LanguageManager.Instance.TryGet(info.DisplayResKey)
                    ?? LanguageManager.Instance["GCW_LegacyType_Unsupported"];

        /// <summary>页签标题：本地化标题 + 行数（「测试项（3）」）。</summary>
        private static string FormatTabHeader(string titleKey, int count)
            => string.Format(
                CultureInfo.CurrentCulture,
                LanguageManager.Instance["GCW_TabWithCount"],
                LanguageManager.Instance[titleKey],
                count);

        /// <summary>
        /// 新行排序号：测试项与计算项生成后都是输出项、共用同一条排序号序列，
        /// 只取本页签最大值 +1 会让新增行与另一页签撞号（输出列表出现两个 1）。
        /// </summary>
        private int NextSortNumber()
        {
            int max = 0;
            if (TestItems.Count > 0)
            {
                max = Math.Max(max, TestItems.Max(r => r.SortNumber));
            }

            if (Calculations.Count > 0)
            {
                max = Math.Max(max, Calculations.Max(r => r.SortNumber));
            }

            return max + 1;
        }

        private void AddTestItem()
        {
            if (LegacyTypeMapping is not { } mapping)
            {
                // 没有映射表就没有可选的测试类型，新增的行永远无法生成
                NoticeText = MissingMappingNotice;
                return;
            }

            // 名称留空、标记为自动命名：选定测试类型后立即填成「类型名 + 序号」
            GraphTableTestItemRow row = new()
            {
                SortNumber = NextSortNumber(),
                IsAutoName = true,
                Mapping = mapping,
                TestTypeCode = 0,
                JudgeEnabled = true,
                IsEnabled = true
            };
            TestItems.Add(row);
            SelectedRow = row;
        }

        private void RemoveTestItem()
        {
            if (SelectedRow is null || !TestItems.Remove(SelectedRow))
            {
                return;
            }

            SelectedRow = TestItems.LastOrDefault();
        }

        /// <summary>
        /// 范围可视化编辑：双击范围单元格与单元格内的编辑按钮共用一条路径。
        /// 写回走行上的通知属性（TorqueRange/AngleRange），单元格文本即时刷新；
        /// 不自动重跑诊断——与直接改表格其它单元格保持一致，诊断由「预检 / 生成」刷新。
        /// </summary>
        private void EditTestItemRange(GraphTableTestItemRow? row, bool isTorque)
        {
            if (row is null)
            {
                return;
            }

            string? edited = RangeEditorLauncher.Edit(isTorque ? row.TorqueRange : row.AngleRange);
            if (edited is null)
            {
                return;
            }

            if (isTorque)
            {
                row.TorqueRange = edited;
            }
            else
            {
                row.AngleRange = edited;
            }
        }

        /// <summary>
        /// 计算项范围可视化编辑（选取/判定两列共用）：双击范围单元格与单元格内按钮同一路径。
        /// 写回走行上的通知属性（SelectRange/JudgeRange），单元格文本即时刷新；不自动重跑诊断。
        /// </summary>
        private void EditCalculationRange(GraphTableCalculationRow? row, bool isSelect)
        {
            if (row is null)
            {
                return;
            }

            string? edited = RangeEditorLauncher.Edit(isSelect ? row.SelectRange : row.JudgeRange);
            if (edited is null)
            {
                return;
            }

            if (isSelect)
            {
                row.SelectRange = edited;
            }
            else
            {
                row.JudgeRange = edited;
            }
        }

        #endregion

        #region 计算项录入

        /// <summary>计算项集合变化：派生计数刷新 + 逐行订阅变化 + 按类型重排自动名称（与测试项同构）。</summary>
        private void OnCalcItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            MarkTableDirty();

            if (e.OldItems is not null)
            {
                foreach (GraphTableCalculationRow row in e.OldItems.OfType<GraphTableCalculationRow>())
                {
                    row.PropertyChanged -= OnCalcItemPropertyChanged;
                }
            }

            if (e.NewItems is not null)
            {
                foreach (GraphTableCalculationRow row in e.NewItems.OfType<GraphTableCalculationRow>())
                {
                    row.PropertyChanged += OnCalcItemPropertyChanged;
                }
            }

            OnRowsChanged();
            ApplyCalcAutoNames();
        }

        private void OnCalcItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not GraphTableCalculationRow row)
            {
                return;
            }

            MarkTableDirty();

            switch (e.PropertyName)
            {
                case nameof(GraphTableCalculationRow.CalculateTypeCode):
                    // 换了计算类型：仍属自动命名的行跟着换类型名（计算类型恒有默认 0，不像测试项有未选态）
                    ApplyCalcAutoNames();
                    break;
                case nameof(GraphTableCalculationRow.Name) when !_isApplyingAutoName:
                    // 用户手改过名称：退出自动命名，之后再改类型/增删行都不再覆写
                    row.IsAutoName = false;
                    break;
            }
        }

        /// <summary>
        /// 计算项自动命名：名称为自动生成的行按「计算类型本地化名 + 该类型内的顺序号」重排。
        /// 导入手改过名称的行一律不动（口径同 <see cref="ApplyAutoNames"/>）。
        /// </summary>
        private void ApplyCalcAutoNames()
        {
            if (_isApplyingAutoName)
            {
                return;
            }

            Dictionary<int, int> counters = [];
            _isApplyingAutoName = true;
            try
            {
                foreach (GraphTableCalculationRow row in Calculations)
                {
                    if (!row.IsAutoName)
                    {
                        continue;
                    }

                    int index = counters.TryGetValue(row.CalculateTypeCode, out int used) ? used + 1 : 1;
                    counters[row.CalculateTypeCode] = index;
                    row.Name = $"{CalcTypeName(row.CalculateTypeCode)} {index}";
                }
            }
            finally
            {
                _isApplyingAutoName = false;
            }
        }

        /// <summary>计算类型本地化名（不带码前缀；缺键回退「不支持的测试类型」）。</summary>
        private static string CalcTypeName(int code)
            => LanguageManager.Instance.TryGet(CalcTypeKeyPrefix + code.ToString(CultureInfo.InvariantCulture))
                ?? LanguageManager.Instance["GCW_LegacyType_Unsupported"];

        /// <summary>计算类型显示文本（「码 · 本地化名」；同测试类型口径）。</summary>
        internal static string DescribeCalcType(int code)
            => $"{code} · {CalcTypeName(code)}";

        private void AddCalculation()
        {
            // 新行默认自定义表达式（CalculateTypeCode=0），名称标记自动命名：立即填成「类型名 + 序号」
            GraphTableCalculationRow row = new()
            {
                SourceId = Guid.NewGuid(),
                SortNumber = NextSortNumber(),
                IsAutoName = true,
                CalculateTypeCode = 0,
                JudgeEnabled = true,
                IsEnabled = true
            };
            Calculations.Add(row);
            SelectedCalculation = row;
        }

        private void RemoveCalculation()
        {
            if (SelectedCalculation is null || !Calculations.Remove(SelectedCalculation))
            {
                return;
            }

            SelectedCalculation = Calculations.LastOrDefault();
        }

        /// <summary>
        /// 计算项表达式可视化编辑：候选变量 = 当前行已有引用（保名保轴）+ 尚未被引用的测试行（续分配新名）。
        /// 编辑器确定后以各变量已选轴重建 <c>nameMap</c>，交 <see cref="GraphTableCalculationRow.ApplyEditedExpression"/>
        /// 拆回 Tokens（转换器生成时会按 (行,轴) 首现顺序重算命名，VM 分配名仅影响本轮 round-trip）。
        /// 不自动重跑诊断——与改测试项范围一致，诊断由「预检 / 生成」刷新。
        /// </summary>
        private void EditCalculationExpression(GraphTableCalculationRow? row)
        {
            if (row is null)
            {
                return;
            }

            // XY 语义为「点类型」：区间/查找类型的参考点就是一个点，无需用户选轴（强制 XY、隐藏轴区）；
            // 自定义公式只允许 X/Y（不显示 XY 单选）。老档案里非自定义类型违规记成 X/Y 的，
            // 在 reload 时一并规范化为 XY（转换器本就只看 TestId、不看轴，容忍旧数据）。
            bool isIntervalOrLookup = row.CalculationInfo?.Kind
                is LegacyCalculationKind.Interval or LegacyCalculationKind.Lookup;

            // CustomFormula：走 Custom 模式（原始点输入 + 自定义变量名），允许同一个点同时命名为 X 与 Y 两个变量
            if (!isIntervalOrLookup)
            {
                EditCustomFormulaExpression(row);
                return;
            }

            List<ExpressionEditorVariable> variables = [];
            Dictionary<string, Guid> nameToRow = [];
            HashSet<Guid> referenced = [];

            // ① 已有引用：沿用当前变量名与轴（名字由 GetVariableReferences 按首现顺序分配，与文本一致）
            List<CalculationVariableReference> references = [.. row.GetVariableReferences()];
            foreach (CalculationVariableReference reference in references)
            {
                GraphTableTestItemRow? target = TestItems.FirstOrDefault(r => r.SourceId == reference.TestId);
                if (target is null)
                {
                    // 引用行已删：不列进候选（保留在文本里由转换器报引用诊断）
                    continue;
                }

                referenced.Add(reference.TestId);
                (ExpressionEditorAxis allowed, ExpressionEditorAxis fallbackDefault) = ComputeAxisRules(target);
                ExpressionEditorAxis axis = (ExpressionEditorAxis)reference.Axis;
                if (isIntervalOrLookup)
                {
                    allowed = ExpressionEditorAxis.XY;
                    fallbackDefault = ExpressionEditorAxis.XY;
                    axis = ExpressionEditorAxis.XY;
                }
                variables.Add(new ExpressionEditorVariable
                {
                    Name = reference.VariableName,
                    DisplayName = BuildVariableDisplayName(reference.VariableName, target),
                    AllowedAxes = allowed,
                    DefaultAxis = axis == ExpressionEditorAxis.None ? fallbackDefault : axis,
                    SelectedAxis = axis
                });
                nameToRow[reference.VariableName] = target.SourceId;
            }

            // ② 未被引用的测试行：从现有引用数之后续分配新名（Get(0..n-1) 已被占用）
            int nextIndex = references.Count;
            foreach (GraphTableTestItemRow target in TestItems)
            {
                if (referenced.Contains(target.SourceId))
                {
                    continue;
                }

                string name = LegacyVariableNaming.Get(nextIndex++);
                (ExpressionEditorAxis allowed, ExpressionEditorAxis defaultAxis) = ComputeAxisRules(target);
                if (isIntervalOrLookup)
                {
                    allowed = ExpressionEditorAxis.XY;
                    defaultAxis = ExpressionEditorAxis.XY;
                }
                variables.Add(new ExpressionEditorVariable
                {
                    Name = name,
                    DisplayName = BuildVariableDisplayName(name, target),
                    AllowedAxes = allowed,
                    DefaultAxis = defaultAxis,
                    SelectedAxis = defaultAxis
                });
                nameToRow[name] = target.SourceId;
            }

            ExpressionEditorRequest request = new()
            {
                CurrentText = row.GetExpressionText(),
                AvailableVariables = variables,
                // 区间/查找：轴区整体隐藏（点类型强制 XY）；自定义公式：显示 X/Y，但不给 XY
                EnableAxisSelection = !isIntervalOrLookup,
                AllowXyAxisSelection = false
            };

            string? edited = ExpressionEditorLauncher.Edit(request);
            if (edited is null)
            {
                return;
            }

            // 确定后：变量名 → (行, 编辑器选定轴)；轴码值与 VariableAxisType 一致（None=0/X=1/Y=2/XY=3）
            Dictionary<string, (Guid TestId, int Axis)> nameMap = [];
            foreach (ExpressionEditorVariable variable in variables)
            {
                if (nameToRow.TryGetValue(variable.Name, out Guid id))
                {
                    nameMap[variable.Name] = (id, (int)variable.SelectedAxis);
                }
            }

            row.ApplyEditedExpression(
                edited,
                nameMap,
                id => TestItems.FirstOrDefault(r => r.SourceId == id)?.Name);
        }

        /// <summary>
        /// CustomFormula 计算项的表达式编辑（Custom 模式）：候选为测试项原始输入，用户在编辑器内自定义变量名 + 选轴，
        /// 使同一个点可同时命名成 X 与 Y 两个变量。确定后按各变量已选轴回写 nameMap → Tokens（自定义名存于 token.VariableName，
        /// 由 <see cref="GraphTableCalculationRow.GetVariableReferences"/> 优先采纳以跨重开保名）。
        /// </summary>
        private void EditCustomFormulaExpression(GraphTableCalculationRow row)
        {
            // 候选＝全部测试行（原始输入）；轴规则沿用 ComputeAxisRules（AverageX/Y 单轴禁选）
            List<ExpressionEditorInput> inputs = [];
            foreach (GraphTableTestItemRow target in TestItems)
            {
                string id = target.SourceId.ToString();
                (ExpressionEditorAxis allowed, ExpressionEditorAxis defaultAxis) = ComputeAxisRules(target);
                inputs.Add(new ExpressionEditorInput
                {
                    Id = id,
                    DisplayName = target.Name.Length > 0 ? target.Name : id,
                    Kind = DataKind.Value,
                    AllowedAxes = allowed,
                    DefaultAxis = defaultAxis
                });
            }

            // 已有引用转编辑器已定义变量（保名保轴；引用行已删则不列，留给转换器报诊断）
            List<ExpressionEditorVariable> existing = [];
            foreach (CalculationVariableReference reference in row.GetVariableReferences())
            {
                GraphTableTestItemRow? target = TestItems.FirstOrDefault(r => r.SourceId == reference.TestId);
                if (target is null)
                {
                    continue;
                }

                (ExpressionEditorAxis allowed, ExpressionEditorAxis fallback) = ComputeAxisRules(target);
                ExpressionEditorAxis axis = (ExpressionEditorAxis)reference.Axis;
                if (axis == ExpressionEditorAxis.None)
                {
                    axis = fallback;
                }

                string inputDisplay = target.Name.Length > 0 ? target.Name : reference.TestId.ToString();
                existing.Add(new ExpressionEditorVariable
                {
                    Name = reference.VariableName,
                    DisplayName = ExpressionEditorViewModel.BuildCustomDisplayName(reference.VariableName, inputDisplay, axis),
                    InputId = reference.TestId.ToString(),
                    InputKind = DataKind.Value,
                    AllowedAxes = allowed,
                    DefaultAxis = axis,
                    SelectedAxis = axis
                });
            }

            ExpressionEditorRequest request = new()
            {
                CurrentText = row.GetExpressionText(),
                NamingMode = ExpressionEditorNamingMode.Custom,
                AvailableInputs = inputs,
                ExistingVariables = existing,
                // Custom 公式只用 X/Y（不提供 XY）；轴随自定义变量一同写回 token
                EnableAxisSelection = true
            };

            ExpressionEditorResult? result = ExpressionEditorLauncher.EditWithVariables(request);
            if (result is null)
            {
                return;
            }

            // 变量名 → (行, 编辑器选定轴)；轴码值与 VariableAxisType 一致（None=0/X=1/Y=2/XY=3）
            Dictionary<string, (Guid TestId, int Axis)> nameMap = [];
            foreach (ExpressionEditorVariable variable in result.Variables)
            {
                if (Guid.TryParse(variable.InputId, out Guid testId))
                {
                    nameMap[variable.Name] = (testId, (int)variable.SelectedAxis);
                }
            }

            row.ApplyEditedExpression(
                result.Text,
                nameMap,
                id => TestItems.FirstOrDefault(r => r.SourceId == id)?.Name);
        }

        /// <summary>轴禁选规则（镜像老编辑器 EditCalculateView：平均值行无法参与另一轴坐标偏移）。</summary>
        private static (ExpressionEditorAxis Allowed, ExpressionEditorAxis Default) ComputeAxisRules(GraphTableTestItemRow target)
        {
            return target.TestTypeInfo?.Kind switch
            {
                LegacyTestKind.AverageY => (ExpressionEditorAxis.Y, ExpressionEditorAxis.Y),
                LegacyTestKind.AverageX => (ExpressionEditorAxis.X, ExpressionEditorAxis.X),
                _ => (ExpressionEditorAxis.XY, ExpressionEditorAxis.Y)
            };
        }

        /// <summary>变量下拉显示文本（“A — 行名”；行名为空时只显变量名）。</summary>
        private static string BuildVariableDisplayName(string name, GraphTableTestItemRow target)
            => target.Name.Length > 0 ? $"{name} — {target.Name}" : name;

        #endregion

        #region 生成

        private void RefreshDiagnostics()
        {
            if (LegacyTypeMapping is null)
            {
                Diagnostics.Clear();
                GenerateSummary = string.Empty;
                NoticeText = MissingMappingNotice;
                return;
            }

            // 预检与生成走同一条转换路径：诊断口径一致，用户点「预检」看到的就是生成时会看到的
            RunConversion();
        }

        private void Generate()
        {
            if (LegacyTypeMapping is null)
            {
                NoticeText = MissingMappingNotice;
                return;
            }

            GraphConversionResult result = RunConversion();
            if (result.HasErrors || result.Graph is null)
            {
                // 有 Error：只在诊断区展示，不落图（避免半张错误的图进档案）
                return;
            }

            IReadOnlyList<GraphValidationError> errors = GraphValidator.ValidateDetailed(result.Graph, _owner.GetTool);
            if (errors.Count > 0)
            {
                foreach (GraphValidationError error in errors)
                {
                    Diagnostics.Add(new GraphWizardDiagnosticItem
                    {
                        Severity = GraphTableSeverity.Error,
                        Text = error.Message
                    });
                }

                return;
            }

            if (ConfirmReplace is not null && !ConfirmReplace(LanguageManager.Instance["GCW_ReplaceConfirm"]))
            {
                return;
            }

            string? replaceError = _owner.ReplaceGraph(result.Graph.Nodes, result.Graph.OverallLevelSourceId);
            if (replaceError is not null)
            {
                NoticeText = replaceError;
                return;
            }

            CloseAction?.Invoke();
        }

        /// <summary>把表格现值交给转换器，并刷新诊断区与生成摘要。</summary>
        private GraphConversionResult RunConversion()
        {
            // 曲线原始输入名与颜色随模块声明传给生成器：曲线输出节点直接用曲线原名（图例即曲线名），
            // 并各取一只颜色，避免自动生成的多条曲线全用同一个默认色
            List<LegacyCurveSource> curveSources =
                [.. _owner.SourceInputKeys.Select(option => new LegacyCurveSource(option.Value, option.Display, option.ColorHex))];

            GraphConversionResult result = GraphTableConverter.Convert(
                BuildDocument(),
                curveSources,
                _owner.ToolRegistry);

            Diagnostics.Clear();
            AppendDiagnostics(result.Diagnostics);
            GenerateSummary = DescribeStatistics(result.Statistics);
            return result;
        }

        /// <summary>用表格现值组装文档（不带导入诊断：不可转换的行导入时已丢弃，其诊断不应阻断生成）。</summary>
        private GraphTableDocument BuildDocument()
        {
            // 调用方（RunConversion 的两个入口）已守卫非空：未声明映射时不会走到这里
            LegacyTestTypeMapping mapping = LegacyTypeMapping!;
            GraphTableDocument table = new()
            {
                ArchiveName = SelectedArchive?.Name ?? string.Empty,
                Filter = SelectedArchive?.Filter ?? LegacyFilterSettings.None,
                OverallLevelSourceTestId = _table?.OverallLevelSourceTestId ?? Guid.Empty,
                Mapping = mapping
            };

            // 逐行对齐当前模块的映射表：导入过 A 模块档案、再切到 B 模块手工建表时，
            // 同名码的解释必须跟随当前模块，否则生成阶段会按错表建链
            foreach (GraphTableTestItemRow row in TestItems)
            {
                row.Mapping = mapping;
            }

            table.TestItems.AddRange(TestItems);
            table.Calculations.AddRange(Calculations);
            return table;
        }

        #endregion

        #region 文案格式化

        /// <summary>滤波摘要：类型 + 参数 + 会生成几个节点。</summary>
        private static string DescribeFilter(LegacyFilterSettings filter)
        {
            if (!filter.IsEnabled)
            {
                return LanguageManager.Instance["GCW_FilterNone"];
            }

            string parameters = filter.Type switch
            {
                1 => string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["GCW_FilterMovingAverage"],
                    filter.WindowSize,
                    filter.Times),
                2 => string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["GCW_FilterLowPass"],
                    filter.Alpha.ToString("0.###", CultureInfo.CurrentCulture),
                    filter.Times),
                _ => string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["GCW_FilterButterworth"],
                    filter.CutoffFrequency.ToString("0.###", CultureInfo.CurrentCulture),
                    filter.Times)
            };

            return string.Format(CultureInfo.CurrentCulture, LanguageManager.Instance["GCW_FilterSummary"], parameters);
        }

        /// <summary>测试类型显示文本（「码 · 本地化名」；未选择时单独文案）。按行的映射表解析，
        /// 同码在不同模块显示不同语义名。</summary>
        internal static string DescribeTestType(LegacyTestTypeInfo? info)
        {
            if (info is null || info.Code <= 0)
            {
                return LanguageManager.Instance["GCW_TypeUnselected"];
            }

            string name = LanguageManager.Instance.TryGet(info.DisplayResKey)
                ?? LanguageManager.Instance["GCW_LegacyType_Unsupported"];
            return $"{info.Code} · {name}";
        }

        /// <summary>节点计数摘要。</summary>
        private static string DescribeStatistics(GraphConversionStatistics statistics)
        {
            return statistics.Total == 0
                ? LanguageManager.Instance["GCW_NoRows"]
                : string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["GCW_GenerateSummary"],
                    statistics.Total,
                    statistics.SourceCount,
                    statistics.FilterCount,
                    statistics.AlgorithmCount,
                    statistics.CorrectionCount,
                    statistics.OutputCount,
                    statistics.CurveOutputCount,
                    statistics.PersistenceCount);
        }

        private void AppendDiagnostics(IEnumerable<GraphTableDiagnostic> diagnostics)
        {
            foreach (GraphTableDiagnostic diagnostic in diagnostics)
            {
                Diagnostics.Add(new GraphWizardDiagnosticItem
                {
                    Severity = diagnostic.Severity,
                    Text = FormatDiagnostic(diagnostic)
                });
            }
        }

        /// <summary>诊断码 → 本地化文本（键缺失回退码名，不让漏配变成空白行）。</summary>
        private static string FormatDiagnostic(GraphTableDiagnostic diagnostic)
        {
            string template = LanguageManager.Instance.TryGet(DiagnosticKeyPrefix + diagnostic.Code)
                ?? diagnostic.Code.ToString();
            string text = diagnostic.Args.Count == 0
                ? template
                : FormatArgs(template, diagnostic.Args);
            return diagnostic.RowName.Length > 0 ? $"{diagnostic.RowName} — {text}" : text;
        }

        private static string FormatArgs(string template, IReadOnlyList<string> args)
        {
            try
            {
                return string.Format(CultureInfo.CurrentCulture, template, [.. args.Cast<object>()]);
            }
            catch (FormatException)
            {
                // 文案占位符与参数个数不符时退化为「原文 + 参数」，便于现场定位漏配
                return $"{template} ({string.Join(", ", args)})";
            }
        }

        #endregion
    }

    /// <summary>测试类型下拉项（Code 与 <see cref="GraphTableTestItemRow.TestTypeCode"/> 对齐）。</summary>
    public sealed class GraphWizardTestTypeOption
    {
        /// <summary>ArchiveTestType 数值（0 = 未选择）</summary>
        public int Code { get; init; }

        /// <summary>显示文本</summary>
        public string Display { get; init; } = string.Empty;
    }

    /// <summary>计算类型下拉项（Code 与 <see cref="GraphTableCalculationRow.CalculateTypeCode"/> 对齐；0 = 自定义表达式）。</summary>
    public sealed class GraphWizardCalcTypeOption
    {
        /// <summary>ArchiveCalculateTestType 数值（0 = CustomFormula）</summary>
        public int Code { get; init; }

        /// <summary>显示文本</summary>
        public string Display { get; init; } = string.Empty;
    }

    /// <summary>诊断区一行（Severity 供样式触发器选色，Text 已本地化）。</summary>
    public sealed class GraphWizardDiagnosticItem
    {
        public GraphTableSeverity Severity { get; init; }

        public string Text { get; init; } = string.Empty;

        public bool IsError => Severity == GraphTableSeverity.Error;

        public bool IsWarning => Severity == GraphTableSeverity.Warning;

        public bool IsInfo => Severity == GraphTableSeverity.Info;
    }

    /// <summary>测试类型契约 → 「码 · 本地化名」（只读展示列用；编辑列走 ComboBox）。
    /// 入参是行上的 <c>TestTypeInfo</c>（已按该行映射表解析），不能改回传码：
    /// 同一码在扭力/虚位两张表里语义不同，按码全局查文案会显示错的类型名。</summary>
    public sealed class LegacyTestTypeTextConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is LegacyTestTypeInfo info
                ? GraphCreationWizardViewModel.DescribeTestType(info)
                : string.Empty;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>计算类型码 → 「码 · 本地化名」（计算项只读展示列用；编辑列走 ComboBox）。</summary>
    public sealed class LegacyCalcTypeTextConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is int code ? GraphCreationWizardViewModel.DescribeCalcType(code) : string.Empty;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>作用曲线 → 本地化曲线名（去程/回程；无曲线语义时留空）。</summary>
    public sealed class LegacyCurveTextConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            LegacyCurve.Go => LanguageManager.Instance["GCW_CurveGo"],
            LegacyCurve.Back => LanguageManager.Instance["GCW_CurveBack"],
            _ => string.Empty
        };

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
