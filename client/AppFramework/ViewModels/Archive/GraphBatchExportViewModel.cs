using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Profile.Serialization;
using AppFramework.UI.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;
// 别名：避开 AppFramework.Core.LogHelper 命名空间与同名类的查找歧义
using AppLogger = AppFramework.Core.LogHelper.AppLogger;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>批量导出的曲线来源（需求「两者都要」）。</summary>
    public enum CaseCurveSource
    {
        /// <summary>按目录批量：扫描总目录，逐条取总曲线重新切段</summary>
        Directory = 0,

        /// <summary>用当前预览曲线：跳过扫描与切段，单条按内存曲线重算</summary>
        PreviewMemory = 1,
    }

    /// <summary>下拉选项（<c>DisplayMemberPath=Label</c> / <c>SelectedValuePath=Value</c>）。</summary>
    /// <param name="Label">本地化显示名</param>
    /// <param name="Value">绑定值</param>
    public sealed record BatchChoiceItem(string Label, object Value);

    /// <summary>
    /// 数据链预览页的「批量导出」抽屉 VM：选源目录 → 递归识别每条明细 → 按模块规则切段重跑 →
    /// 按目标存盘结构写出完整结构，全程有进度、可取消、结束后逐条给出成功/跳过/失败明细。
    /// <para>
    /// 职责边界：本类只做 UI 编排（目录选择、扫描触发、进度与结果展示），真正的执行在
    /// <see cref="CaseBatchExporter"/>（Service 内、可单测）。模块差异全部经
    /// <see cref="ICaseCurveAdapter"/> / <see cref="CaseRenderSources"/> 注入，本类不含任何
    /// 「扭力 2 段 / 虚位 3 段」之类的模块知识。
    /// </para>
    /// <para>
    /// 图快照由编排器在构造时克隆，因此批次执行期间用户继续改图不会让结果漂移。
    /// </para>
    /// </summary>
    public sealed class GraphBatchExportViewModel : ViewModelBase, IDisposable
    {
        /// <summary>固定范围默认值（现场口径）；模块规格只决定「有没有图表」，不再提供范围数值</summary>
        private const double FallbackChartRangeXMin = -120d;
        private const double FallbackChartRangeXMax = 40d;
        private const double FallbackChartRangeYMin = -300d;
        private const double FallbackChartRangeYMax = 400d;

        private readonly GraphEditorViewModel _editor;
        private readonly ProcessingGraphEngine _engine;
        private readonly Func<ICaseCurveAdapter?> _adapterProvider;
        private readonly Func<CaseRenderSources?> _renderSourcesProvider;
        private readonly ICaseImageRenderer? _imageRenderer;
        private readonly Func<IReadOnlyDictionary<string, CurveData>> _memoryCurvesProvider;
        private readonly Func<CaseRecord> _memoryCaseProvider;
        private readonly Action<CaseBatchItemResult>? _onOpenResultFolder;

        private CaseScanResult _scan = CaseScanResult.Empty;
        private CancellationTokenSource? _cts;
        private bool _disposed;
        private bool _isOpen;
        private bool _isBusy;
        private CaseCurveSource _curveSource = CaseCurveSource.Directory;
        private CaseStorageLayout _sourceLayout = CaseStorageLayout.Current;
        private CaseStorageLayout _targetLayout = CaseStorageLayout.Current;
        private string _sourceRoot = string.Empty;
        private string _targetRoot = string.Empty;
        private bool _renderImages = true;
        private bool _useFixedChartRange;
        private double _chartRangeXMin = FallbackChartRangeXMin;
        private double _chartRangeXMax = FallbackChartRangeXMax;
        private double _chartRangeYMin = FallbackChartRangeYMin;
        private double _chartRangeYMax = FallbackChartRangeYMax;
        private int _caseCount;
        private string _scanWarnings = string.Empty;
        private double _progressPercent;
        private string _progressText = string.Empty;
        private string _summaryText = string.Empty;
        private SaveButtonState _startState = SaveButtonState.Default;

        /// <summary>
        /// 建立批量导出抽屉 VM。
        /// </summary>
        /// <param name="editor">画布编辑器 VM（取图快照、档案名与数据源键）</param>
        /// <param name="engine">数据链执行引擎</param>
        /// <param name="adapterProvider">模块曲线适配器（未实现 → 全部操作置灰）</param>
        /// <param name="renderSourcesProvider">模块图像能力汇总（图表规格 + 面板模板）</param>
        /// <param name="imageRenderer">图像渲染器（null = 未接渲染工程，仅不生成图像）</param>
        /// <param name="memoryCurvesProvider">当前预览曲线快照（内存源用）</param>
        /// <param name="memoryCaseProvider">当前预览测试信息（内存源用）</param>
        /// <param name="onOpenResultFolder">打开某条产出目录的回调（null = 行内不提供打开）</param>
        public GraphBatchExportViewModel(
            GraphEditorViewModel editor,
            ProcessingGraphEngine engine,
            Func<ICaseCurveAdapter?> adapterProvider,
            Func<CaseRenderSources?> renderSourcesProvider,
            ICaseImageRenderer? imageRenderer,
            Func<IReadOnlyDictionary<string, CurveData>> memoryCurvesProvider,
            Func<CaseRecord> memoryCaseProvider,
            Action<CaseBatchItemResult>? onOpenResultFolder = null)
        {
            _editor = editor ?? throw new ArgumentNullException(nameof(editor));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _adapterProvider = adapterProvider ?? throw new ArgumentNullException(nameof(adapterProvider));
            _renderSourcesProvider = renderSourcesProvider ?? throw new ArgumentNullException(nameof(renderSourcesProvider));
            _imageRenderer = imageRenderer;
            _memoryCurvesProvider = memoryCurvesProvider ?? throw new ArgumentNullException(nameof(memoryCurvesProvider));
            _memoryCaseProvider = memoryCaseProvider ?? throw new ArgumentNullException(nameof(memoryCaseProvider));
            _onOpenResultFolder = onOpenResultFolder;

            CurveSourceOptions =
            [
                new BatchChoiceItem(LanguageManager.Instance["PRV_BatchCurveSourceDirectory"], CaseCurveSource.Directory),
                new BatchChoiceItem(LanguageManager.Instance["PRV_BatchCurveSourceMemory"], CaseCurveSource.PreviewMemory),
            ];
            LayoutOptions =
            [
                new BatchChoiceItem(LanguageManager.Instance["PRV_BatchLayoutLegacy"], CaseStorageLayout.Legacy),
                new BatchChoiceItem(LanguageManager.Instance["PRV_BatchLayoutCurrent"], CaseStorageLayout.Current),
            ];

            _summaryText = string.Empty;

            ChooseSourceRootCommand = ReactiveCommand.Create(ChooseSourceRoot);
            ChooseTargetRootCommand = ReactiveCommand.Create(ChooseTargetRoot);
            RescanCommand = ReactiveCommand.CreateFromTask(RescanAsync, this.WhenAnyValue(x => x.CanScan));
            CloseCommand = ReactiveCommand.Create(() =>
            {
                IsOpen = false;
            });
            CancelCommand = ReactiveCommand.Create(
                () => _cts?.Cancel(),
                this.WhenAnyValue(x => x.IsBusy));
            OpenTargetFolderCommand = ReactiveCommand.Create(
                OpenTargetFolder,
                this.WhenAnyValue(x => x.CanOpenTargetFolder));
            StartCommand = ReactiveCommand.CreateFromTask(
                StartAsync,
                this.WhenAnyValue(
                    x => x.IsBusy, x => x.IsSupported, x => x.TargetRoot,
                    (busy, supported, target) => !busy && supported && !string.IsNullOrWhiteSpace(target)));
        }

        #region 开合与能力

        /// <summary>抽屉开合（<c>AntDrawer.IsOpen</c> 双向）；打开时刷新模块能力</summary>
        public bool IsOpen
        {
            get => _isOpen;
            set
            {
                if (_isOpen == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _isOpen, value);
                if (value)
                {
                    RefreshCapabilities();
                }
            }
        }

        /// <summary>当前模块是否提供批量导出能力（未实现 <see cref="ICaseCurveAdapter"/> → false）</summary>
        public bool IsSupported => _adapterProvider() is not null;

        /// <summary>能力缺失时的说明（未实现适配器 → 置灰提示；否则为空）</summary>
        public string UnsupportedHint =>
            IsSupported ? string.Empty : LanguageManager.Instance["PRV_BatchUnsupportedModule"];

        /// <summary>模块图像能力（图表规格 / 面板模板）</summary>
        private CaseRenderSources? RenderSources => _renderSourcesProvider();

        /// <summary>
        /// 是否可按新曲线重生成图像：需要渲染器在位，且模块至少提供一种图像规格
        /// （图表规格或老结构面板模板）。
        /// </summary>
        public bool CanRenderImages
        {
            get
            {
                if (_imageRenderer is null)
                {
                    return false;
                }

                CaseRenderSources? sources = RenderSources;
                return sources is not null && (sources.ChartSpec is not null || sources.PanelTemplate is not null);
            }
        }

        /// <summary>图像选项说明：模块能力不足时点明缺什么，正常时说明「重绘而非复制旧图」</summary>
        public string RenderImagesHint
        {
            get
            {
                if (_imageRenderer is null)
                {
                    return LanguageManager.Instance["PRV_BatchWarnNoRenderer"];
                }

                CaseRenderSources? sources = RenderSources;
                if (TargetLayout == CaseStorageLayout.Legacy && sources?.PanelTemplate is null)
                {
                    return LanguageManager.Instance["PRV_BatchWarnNoPanelTemplate"];
                }

                return LanguageManager.Instance["PRV_BatchRenderImagesHint"];
            }
        }

        #endregion

        #region 源与目标

        /// <summary>曲线来源（按目录 / 用当前预览曲线）</summary>
        public CaseCurveSource CurveSource
        {
            get => _curveSource;
            set
            {
                if (_curveSource == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _curveSource, value);
                RaiseSourceFlags();
                if (IsDirectorySource)
                {
                    _ = RescanAsync();
                }
            }
        }

        /// <summary>曲线来源下拉选项</summary>
        public IReadOnlyList<BatchChoiceItem> CurveSourceOptions { get; }

        /// <summary>是否按目录批量（决定源目录、源结构与扫描摘要的显隐）</summary>
        public bool IsDirectorySource => _curveSource == CaseCurveSource.Directory;

        /// <summary>源存盘结构（按目录扫描时用于识别明细；内存源时禁用）</summary>
        public CaseStorageLayout SourceLayout
        {
            get => _sourceLayout;
            set
            {
                if (_sourceLayout == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _sourceLayout, value);
                if (IsDirectorySource)
                {
                    _ = RescanAsync();
                }
            }
        }

        /// <summary>目标存盘结构（老/新）</summary>
        public CaseStorageLayout TargetLayout
        {
            get => _targetLayout;
            set
            {
                if (_targetLayout == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _targetLayout, value);
                this.RaisePropertyChanged(nameof(RenderImagesHint));
            }
        }

        /// <summary>结构下拉选项（源与目标共用，只切两侧语义）</summary>
        public IReadOnlyList<BatchChoiceItem> LayoutOptions { get; }

        /// <summary>源总目录（含多条按序列号的明细；选目录即扫描）</summary>
        public string SourceRoot
        {
            get => _sourceRoot;
            set
            {
                string text = value ?? string.Empty;
                if (_sourceRoot == text)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _sourceRoot, text);
                this.RaisePropertyChanged(nameof(CanScan));
                if (IsDirectorySource)
                {
                    _ = RescanAsync();
                }
            }
        }

        /// <summary>目标导出根目录（按目标结构在其下重建档案/工位/日期层级）</summary>
        public string TargetRoot
        {
            get => _targetRoot;
            set
            {
                string text = value ?? string.Empty;
                if (_targetRoot == text)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _targetRoot, text);
                this.RaisePropertyChanged(nameof(CanOpenTargetFolder));
            }
        }

        /// <summary>可扫描（按目录源且源根存在）</summary>
        public bool CanScan => IsDirectorySource && Directory.Exists(SourceRoot);

        /// <summary>
        /// 可打开目标目录：只看是否已填路径，**不再**探测目录是否存在。
        /// <para>
        /// 旧写法 <c>Directory.Exists(TargetRoot)</c> 是瞬时值，而它只在 <see cref="TargetRoot"/> 变更时通知一次：
        /// 手输/粘贴尚未创建的路径时按钮先被置灰，导出把目录建好后没人再通知，按钮就一直点不动。
        /// 目录是否真的在，交给点击时兜底（见 <see cref="OpenTargetFolder"/>）。
        /// </para>
        /// </summary>
        public bool CanOpenTargetFolder => !string.IsNullOrWhiteSpace(_targetRoot);

        /// <summary>是否按新曲线重生成图像（关闭则不产出任何图像，源目录里的旧图也绝不复制）</summary>
        public bool RenderImages
        {
            get => _renderImages;
            set
            {
                this.RaiseAndSetIfChanged(ref _renderImages, value && CanRenderImages);
                this.RaisePropertyChanged(nameof(CanEditChartRange));
            }
        }

        #endregion

        #region 图表范围

        /// <summary>模块是否声明了图表规格（没有图表就没有「显示范围」可设）</summary>
        public bool HasChartSpec => RenderSources?.ChartSpec is not null;

        /// <summary>可勾选「固定图表显示范围」（模块提供了图表规格）</summary>
        public bool CanUseFixedChartRange => HasChartSpec;

        /// <summary>四个范围数值可编辑（已勾选固定、且本批次会生成图表图）</summary>
        public bool CanEditChartRange => _useFixedChartRange && _renderImages && HasChartSpec;

        /// <summary>
        /// 是否使用固定图表显示范围（默认关 = 自动缩放：按曲线数据自适应，整条曲线都在图内）。
        /// <para>
        /// 勾上后按下面四个数值固定显示：超出的曲线会被裁掉，与老程序 <c>InitChart()</c>
        /// 的观感一致；只影响本批次产出的图表图，不改档案、不改数据链。
        /// </para>
        /// </summary>
        public bool UseFixedChartRange
        {
            get => _useFixedChartRange;
            set
            {
                if (_useFixedChartRange == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _useFixedChartRange, value);
                this.RaisePropertyChanged(nameof(CanEditChartRange));
                this.RaisePropertyChanged(nameof(ChartRangeHint));
            }
        }

        /// <summary>固定范围的 X 下限</summary>
        public double ChartRangeXMin
        {
            get => _chartRangeXMin;
            set
            {
                this.RaiseAndSetIfChanged(ref _chartRangeXMin, value);
                this.RaisePropertyChanged(nameof(ChartRangeHint));
            }
        }

        /// <summary>固定范围的 X 上限</summary>
        public double ChartRangeXMax
        {
            get => _chartRangeXMax;
            set
            {
                this.RaiseAndSetIfChanged(ref _chartRangeXMax, value);
                this.RaisePropertyChanged(nameof(ChartRangeHint));
            }
        }

        /// <summary>固定范围的 Y 下限</summary>
        public double ChartRangeYMin
        {
            get => _chartRangeYMin;
            set
            {
                this.RaiseAndSetIfChanged(ref _chartRangeYMin, value);
                this.RaisePropertyChanged(nameof(ChartRangeHint));
            }
        }

        /// <summary>固定范围的 Y 上限</summary>
        public double ChartRangeYMax
        {
            get => _chartRangeYMax;
            set
            {
                this.RaiseAndSetIfChanged(ref _chartRangeYMax, value);
                this.RaisePropertyChanged(nameof(ChartRangeHint));
            }
        }

        /// <summary>当前填写的固定范围（只取这一个矩形：一个 X 区间 + 一个 Y 区间）</summary>
        private CaseChartRange CurrentFixedRange =>
            new(CaseChartRangeMode.Fixed, _chartRangeXMin, _chartRangeXMax, _chartRangeYMin, _chartRangeYMax);

        /// <summary>范围说明：自动缩放的含义 / 固定范围的警示 / 上下限填反的纠错提示</summary>
        public string ChartRangeHint
        {
            get
            {
                if (!HasChartSpec)
                {
                    return LanguageManager.Instance["PRV_BatchChartRangeNoSpec"];
                }

                if (!_useFixedChartRange)
                {
                    return LanguageManager.Instance["PRV_BatchChartRangeHintAuto"];
                }

                return CurrentFixedRange.IsUsable
                    ? LanguageManager.Instance["PRV_BatchChartRangeHintFixed"]
                    : LanguageManager.Instance["PRV_BatchChartRangeInvalid"];
            }
        }

        /// <summary>
        /// 把固定范围的四个数值复位为默认口径（X -120~40、Y -300~400）。
        /// <para>
        /// 只在尚未切到固定模式时调用：自动模式下四个输入框不可编辑，值必定未被改过，
        /// 所以每次打开抽屉都会拿到这套默认值；用户一旦勾了固定，就不再覆盖他填的值。
        /// 范围默认值<b>不取</b>模块规格：模块声明的是老程序 <c>InitChart()</c> 的兜底窗口，
        /// 批量导出要的是现场这套更宽的视野（曲线两端都留得下）。
        /// </para>
        /// </summary>
        private void SyncChartRangeDefaults()
        {
            ChartRangeXMin = FallbackChartRangeXMin;
            ChartRangeXMax = FallbackChartRangeXMax;
            ChartRangeYMin = FallbackChartRangeYMin;
            ChartRangeYMax = FallbackChartRangeYMax;
        }

        #endregion

        #region 扫描结果

        /// <summary>识别到的明细条数</summary>
        public int CaseCount
        {
            get => _caseCount;
            private set
            {
                if (_caseCount == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _caseCount, value);
                this.RaisePropertyChanged(nameof(ScanSummaryText));
            }
        }

        /// <summary>扫描摘要文案</summary>
        public string ScanSummaryText => _caseCount > 0
            ? string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_BatchScanFoundFormat"], _caseCount)
            : LanguageManager.Instance["PRV_BatchScanNone"];

        /// <summary>扫描警告（多行；空 = 无警告）</summary>
        public string ScanWarnings
        {
            get => _scanWarnings;
            private set
            {
                if (_scanWarnings == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _scanWarnings, value);
                this.RaisePropertyChanged(nameof(HasScanWarnings));
            }
        }

        /// <summary>有扫描警告（红字区显隐）</summary>
        public bool HasScanWarnings => _scanWarnings.Length > 0;

        #endregion

        #region 进度与结果

        /// <summary>正在执行（禁用开始/切换参数，显示取消）</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (_isBusy == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _isBusy, value);
                this.RaisePropertyChanged(nameof(CanEditInputs));
            }
        }

        /// <summary>执行期间禁用参数区（避免中途换源/换结构造成结果与参数不符）</summary>
        public bool CanEditInputs => !_isBusy;

        /// <summary>进度百分比（0~100）</summary>
        public double ProgressPercent
        {
            get => _progressPercent;
            private set => this.RaiseAndSetIfChanged(ref _progressPercent, value);
        }

        /// <summary>进度文案（「正在导出 x/y：SN」）</summary>
        public string ProgressText
        {
            get => _progressText;
            private set => this.RaiseAndSetIfChanged(ref _progressText, value);
        }

        /// <summary>逐条结果（按执行顺序追加）</summary>
        public ObservableCollection<CaseBatchItemViewModel> Results { get; } = [];

        /// <summary>结束后汇总文案（成功/跳过/失败/取消 + 首条失败原因；无失败时给首条警告）</summary>
        public string SummaryText
        {
            get => _summaryText;
            private set
            {
                if (_summaryText == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _summaryText, value);
                this.RaisePropertyChanged(nameof(HasResult));
            }
        }

        /// <summary>有结果（汇总 + 明细区显隐）</summary>
        public bool HasResult => _summaryText.Length > 0;

        /// <summary>
        /// 开始按钮状态（执行中 = 处理中转圈，结束 = 成功对勾 / 失败叉号）。
        /// 控件侧 <c>SaveButtonState</c> 是 <c>BindsTwoWayByDefault</c>：停留结束会向源回写 Default，
        /// 故必须有公开 setter（与预览页 RunState / ExportState 同一口径，只读属性会让绑定直接报错）。
        /// </summary>
        public SaveButtonState StartState
        {
            get => _startState;
            set => this.RaiseAndSetIfChanged(ref _startState, value);
        }

        #endregion

        #region 命令

        /// <summary>选择源总目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> ChooseSourceRootCommand { get; }

        /// <summary>选择目标导出根目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> ChooseTargetRootCommand { get; }

        /// <summary>重新扫描源目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> RescanCommand { get; }

        /// <summary>开始批量导出</summary>
        public ReactiveCommand<RxVoid, RxVoid> StartCommand { get; }

        /// <summary>取消正在执行的批次（已完成的条目保留结果）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }

        /// <summary>收起抽屉</summary>
        public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }

        /// <summary>打开目标导出根目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenTargetFolderCommand { get; }

        #endregion

        /// <summary>刷新模块能力相关属性（抽屉打开时调用：档案可能刚切换过模块）</summary>
        private void RefreshCapabilities()
        {
            this.RaisePropertyChanged(nameof(IsSupported));
            this.RaisePropertyChanged(nameof(UnsupportedHint));
            this.RaisePropertyChanged(nameof(CanRenderImages));
            this.RaisePropertyChanged(nameof(RenderImagesHint));
            if (!CanRenderImages)
            {
                _renderImages = false;
                this.RaisePropertyChanged(nameof(RenderImages));
            }
            else if (!_renderImages)
            {
                _renderImages = true;
                this.RaisePropertyChanged(nameof(RenderImages));
            }

            this.RaisePropertyChanged(nameof(HasChartSpec));
            this.RaisePropertyChanged(nameof(CanUseFixedChartRange));
            if (!HasChartSpec)
            {
                // 模块没有图表规格：固定范围无处可用，强制回自动缩放
                _useFixedChartRange = false;
                this.RaisePropertyChanged(nameof(UseFixedChartRange));
            }
            else if (!_useFixedChartRange)
            {
                // 尚未切到固定模式：顺带把默认值跟到当前模块的老程序范围
                SyncChartRangeDefaults();
            }

            this.RaisePropertyChanged(nameof(CanEditChartRange));
            this.RaisePropertyChanged(nameof(ChartRangeHint));
        }

        /// <summary>源切换后刷新派生标志</summary>
        private void RaiseSourceFlags()
        {
            this.RaisePropertyChanged(nameof(IsDirectorySource));
            this.RaisePropertyChanged(nameof(CanScan));
            if (!IsDirectorySource)
            {
                _scan = CaseScanResult.Empty;
                CaseCount = 0;
                ScanWarnings = string.Empty;
            }
        }

        /// <summary>选择目录（FolderBrowserDialog；取消保持原值）</summary>
        private void ChooseSourceRoot() => SourceRoot = ChooseFolder(SourceRoot, "PRV_BatchSourceRoot");

        /// <summary>选择目标目录</summary>
        private void ChooseTargetRoot() => TargetRoot = ChooseFolder(TargetRoot, "PRV_BatchTargetRoot");

        /// <summary>目录选择通用实现（与导出抽屉的 ChooseExportFolder 同款写法）</summary>
        private static string ChooseFolder(string current, string titleKey)
        {
            try
            {
                System.Windows.Forms.FolderBrowserDialog dialog = new()
                {
                    Description = LanguageManager.Instance[titleKey],
                    ShowNewFolderButton = true,
                    SelectedPath = Directory.Exists(current)
                        ? current
                        : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                };
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                    ? dialog.SelectedPath
                    : current;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to pick batch export folder: {ex.Message}", ex, category: LogCategory.UserAction);
                return current;
            }
        }

        /// <summary>
        /// 扫描源目录（后台；命中运行目录即剪枝）。目标根作为排除目录传入，
        /// 防止「目标导出根在源根之内」时把本次产出重新扫进来。
        /// </summary>
        private async Task RescanAsync()
        {
            if (!CanScan || _disposed)
            {
                return;
            }

            string root = SourceRoot;
            CaseStorageLayout layout = SourceLayout;
            string? excluded = Directory.Exists(TargetRoot) ? TargetRoot : null;
            ICaseCurveAdapter? adapter = _adapterProvider();
            // 档案名=当前数据链所在档案：工位截图上的「档案」下拉框与导出目录层级都用它，不从源路径截取
            string? archiveFallback = _editor.ArchiveName;

            try
            {
                CaseScanResult scan = await Task.Run(
                    () => CaseDirectoryScanner.Scan(root, layout, archiveFallback, excluded, adapter));
                if (_disposed)
                {
                    return;
                }

                _scan = scan;
                CaseCount = scan.Cases.Count;
                ScanWarnings = scan.Warnings.Count == 0
                    ? string.Empty
                    : string.Join(Environment.NewLine, scan.Warnings.Select((warning, index) =>
                        string.Format(CultureInfo.CurrentCulture,
                            LanguageManager.Instance["PRV_BatchScanWarningFormat"], index + 1, warning)));
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to scan batch source: {ex.Message}", ex, category: LogCategory.Data);
                _scan = CaseScanResult.Empty;
                CaseCount = 0;
                ScanWarnings = string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchScanWarningFormat"], 1, ex.Message);
            }
        }

        /// <summary>
        /// 执行批量导出：UI 线程只做快照与展示，后台逐条执行；进度经 <see cref="Progress{T}"/>
        /// 回主线程刷新（<see cref="Progress{T}"/> 在 UI 线程构造，回调天然回 UI 线程）。
        /// </summary>
        private async Task StartAsync()
        {
            if (!IsSupported)
            {
                SummaryText = LanguageManager.Instance["PRV_BatchUnsupportedModule"];
                StartState = SaveButtonState.Failed;
                return;
            }

            if (string.IsNullOrWhiteSpace(TargetRoot))
            {
                SummaryText = LanguageManager.Instance["PRV_BatchNoTargetRoot"];
                StartState = SaveButtonState.Failed;
                return;
            }

            if (IsDirectorySource && string.IsNullOrWhiteSpace(SourceRoot))
            {
                SummaryText = LanguageManager.Instance["PRV_BatchNoSourceRoot"];
                StartState = SaveButtonState.Failed;
                return;
            }

            if (IsDirectorySource && _scan.Cases.Count == 0)
            {
                SummaryText = LanguageManager.Instance["PRV_BatchNoCases"];
                StartState = SaveButtonState.Failed;
                return;
            }

            // 固定范围：下限必须小于上限（相等/反转会让渲染后端算出零宽轴，逐条产出坏图），
            // 在这里一次性拦下，不进入导出流程。
            CaseChartRange? chartRange = null;
            if (UseFixedChartRange && HasChartSpec)
            {
                chartRange = CurrentFixedRange;
                if (!chartRange.IsUsable)
                {
                    SummaryText = LanguageManager.Instance["PRV_BatchChartRangeInvalid"];
                    StartState = SaveButtonState.Failed;
                    return;
                }
            }

            // 老程序保存的「运行轮次_N.csv」是平滑（ProcessCurveSmoothing）+ 变位（Process_PositionOffSet）之后的点，
            // 不是原始采集点：那么再按当前图跑一遍滤波/校正就是二次加工，测试项结果必然与老程序对不上。
            // 先提醒，用户可选「本次导出禁用这些加工节点」——禁用即透传（见 GraphEffectiveView.IsPassThrough），
            // 且只作用于本批次快照，档案与画布保持不变。
            ProcessingGraphDefinition graph = _editor.Graph;
            int enabledProcessors = GraphEffectiveView.CountEnabledProcessors(graph);
            if (enabledProcessors > 0 && ConfirmDisableProcessors(enabledProcessors))
            {
                if (!TryCreateProcessorSuppressedSnapshot(graph, out graph))
                {
                    SummaryText = string.Format(CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_BatchFatalFormat"],
                        LanguageManager.Instance["PRV_BatchProcessorSnapshotFailed"]);
                    StartState = SaveButtonState.Failed;
                    return;
                }
            }

            Results.Clear();
            SummaryText = string.Empty;
            ProgressPercent = 0;
            ProgressText = string.Empty;
            IsBusy = true;
            StartState = SaveButtonState.Saving;

            CancellationTokenSource cts = new();
            _cts = cts;
            ICaseCurveAdapter? adapter = _adapterProvider();
            CaseRenderSources? renderSources = RenderSources;
            // 导出选项的档案名与扫描同口径（数据链所在档案名），保证截图/目录/汇总一致
            CaseBatchOptions options = new(
                SourceLayout, TargetLayout, TargetRoot, _editor.ArchiveName,
                RenderImages: RenderImages && CanRenderImages,
                RenderPanelImage: RenderImages && CanRenderImages,
                ChartRange: chartRange);
            // 数据源键取自编辑器的候选集合（模块声明的键），缺一个即失败并列出键名
            IReadOnlyList<string> sourceKeys = [.. _editor.SourceInputKeys.Select(key => key.Value)];
            Progress<CaseBatchProgress> progress = new(OnProgress);

            try
            {
                CaseBatchExporter exporter = new(_engine, graph, adapter, renderSources, _imageRenderer, sourceKeys);
                CaseScanResult scan = _scan;
                CaseBatchSummary summary = IsDirectorySource
                    ? await exporter.RunDirectoryAsync(scan, options, progress, cts.Token)
                    : await exporter.RunMemoryAsync(
                        _memoryCurvesProvider(), _memoryCaseProvider(), options, progress, cts.Token);

                ApplySummary(summary);
                StartState = summary.Cancelled
                    ? SaveButtonState.Default
                    : summary.FailedCount == 0 ? SaveButtonState.Success : SaveButtonState.Failed;
            }
            catch (OperationCanceledException)
            {
                SummaryText = FormatSummary(0, 0, 0, Results.Count);
                StartState = SaveButtonState.Default;
            }
            catch (Exception ex)
            {
                SummaryText = string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchFatalFormat"], ex.Message);
                StartState = SaveButtonState.Failed;
                AppLogger.Error($"Failed to run batch export: {ex.Message}", ex, category: LogCategory.Data);
            }
            finally
            {
                // 漏网异常兜底：仍是处理中就补置 Failed，按钮不永久转圈
                if (StartState == SaveButtonState.Saving)
                {
                    StartState = SaveButtonState.Failed;
                }

                IsBusy = false;
                _cts = null;
                cts.Dispose();
            }
        }

        /// <summary>
        /// 二次加工提醒：导入的曲线可能已经含老程序的平滑与变位，问「本次导出是否禁用这些加工节点（滤波/校正）」。
        /// 返回 true = 本次导出禁用加工节点（曲线透传给下游）；false = 按原图继续导出（照常加工）。
        /// </summary>
        /// <param name="enabledProcessorCount">启用中的加工节点个数</param>
        /// <returns>是否要在本次导出中禁用加工节点</returns>
        private static bool ConfirmDisableProcessors(int enabledProcessorCount)
        {
            System.Windows.MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchProcessorConfirmFormat"], enabledProcessorCount),
                LanguageManager.Instance["PRV_BatchProcessorConfirmTitle"],
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            return result == System.Windows.MessageBoxResult.Yes;
        }

        /// <summary>
        /// 生成「禁用全部加工节点（滤波/校正）」的图快照：JSON 深拷贝后改禁用位，不动用户正在编辑的图（选“仅本次”）。
        /// </summary>
        /// <param name="graph">当前编辑中的图</param>
        /// <param name="snapshot">成功时为加工节点已禁用的快照，失败时回退为原图</param>
        /// <returns>是否成功生成快照</returns>
        private static bool TryCreateProcessorSuppressedSnapshot(
            ProcessingGraphDefinition graph, out ProcessingGraphDefinition snapshot)
        {
            try
            {
                snapshot = ProfileJson.Clone(graph);
                GraphEffectiveView.DisableProcessors(snapshot);
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error(
                    $"Failed to snapshot graph with processors disabled: {ex.Message}",
                    ex, category: LogCategory.Data);
                snapshot = graph;
                return false;
            }
        }

        /// <summary>进度回调（已在 UI 线程）：刷新进度条并追加刚完成的一条</summary>
        private void OnProgress(CaseBatchProgress progress)
        {
            ProgressPercent = progress.Total <= 0
                ? 0
                : Math.Clamp(progress.Completed * 100d / progress.Total, 0, 100);
            ProgressText = string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_BatchProgressFormat"],
                progress.Completed, progress.Total, progress.CurrentSerial);
            if (progress.LastItem is { } item)
            {
                Results.Add(new CaseBatchItemViewModel(item, _onOpenResultFolder));
            }
        }

        /// <summary>把汇总落到界面：计数文案 + 首条失败原因</summary>
        private void ApplySummary(CaseBatchSummary summary)
        {
            SummaryText = FormatSummary(
                summary.SucceededCount, summary.SkippedCount, summary.FailedCount, summary.CancelledCount);

            string? firstError = summary.Items
                .FirstOrDefault(item => item.Status is CaseBatchItemStatus.Failed or CaseBatchItemStatus.Skipped)?.Error;
            if (!string.IsNullOrWhiteSpace(firstError))
            {
                SummaryText = $"{SummaryText}{Environment.NewLine}{firstError}";
            }
            else
            {
                // 没有失败时也把首条警告摆出来：部分节点/测试项算不出结果时条目仍是「成功」，
                // 只报「成功 316」会让人以为每一条都完整。
                string? firstWarning = summary.Items
                    .SelectMany(item => item.Warnings ?? [])
                    .FirstOrDefault(warning => !string.IsNullOrWhiteSpace(warning));
                if (!string.IsNullOrWhiteSpace(firstWarning))
                {
                    SummaryText = $"{SummaryText}{Environment.NewLine}{firstWarning}";
                }
            }

            if (!string.IsNullOrWhiteSpace(summary.FatalError))
            {
                SummaryText = $"{SummaryText}{Environment.NewLine}{summary.FatalError}";
            }

            // 分段耗时：现场反馈「批量导出慢」时先看这一行定位阶段（读盘/执行/图表/面板/写盘）
            if (summary.Timing is { } timing)
            {
                SummaryText = $"{SummaryText}{Environment.NewLine}{FormatTiming(timing)}";
            }
        }

        /// <summary>耗时摘要（秒，一位小数；与日志同口径）</summary>
        private static string FormatTiming(CaseBatchTiming timing) =>
            string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_BatchTimingFormat"],
                Seconds(timing.TotalMs),
                Seconds(timing.ReadMs),
                Seconds(timing.ExecuteMs),
                Seconds(timing.RenderChartMs),
                Seconds(timing.RenderPanelMs),
                Seconds(timing.WriteMs));

        private static string Seconds(long milliseconds) =>
            (milliseconds / 1000d).ToString("0.0", CultureInfo.InvariantCulture);

        /// <summary>计数文案</summary>
        private static string FormatSummary(int succeeded, int skipped, int failed, int cancelled) =>
            string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_BatchResultFormat"], succeeded, skipped, failed, cancelled);

        /// <summary>
        /// 打开目标导出根目录。目录还没建出来（首次导出前的空输入、路径写错）时回退到
        /// 最近一级已存在的祖先目录，避免点了毫无反应。
        /// </summary>
        private void OpenTargetFolder()
        {
            string? existing = ResolveExistingDirectory(TargetRoot);
            if (existing is null)
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(existing) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to open batch export folder: {ex.Message}", ex, category: LogCategory.UserAction);
            }
        }

        /// <summary>向上找最近一级已存在的目录（路径为空/盘符都不存在 → null）</summary>
        /// <param name="path">待打开的目录（可以尚未创建）</param>
        /// <returns>可交给资源管理器打开的目录，找不到时为 null</returns>
        internal static string? ResolveExistingDirectory(string? path)
        {
            string? current = path?.Trim();
            while (!string.IsNullOrEmpty(current))
            {
                if (Directory.Exists(current))
                {
                    return current;
                }

                try
                {
                    current = Path.GetDirectoryName(current);
                }
                catch (ArgumentException)
                {
                    // 路径里含非法字符：当作不存在，交给调用方静默返回
                    return null;
                }
            }

            return null;
        }

        /// <summary>抽屉随窗口关闭：取消在跑批次并释放令牌源</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }
}
