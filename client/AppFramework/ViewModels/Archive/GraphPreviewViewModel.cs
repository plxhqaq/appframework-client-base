using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;
using AppFramework.Rendering;
using AppFramework.Service.Persistence;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;
using AppFramework.UI.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;
using Application = System.Windows.Application;
// 别名：避开 AppFramework.Core.LogHelper 命名空间与同名类的查找歧义
using AppLogger = AppFramework.Core.LogHelper.AppLogger;
// 别名：WinForms 隐式 using 也引入 System.Drawing，画刷/颜色必须显式定向到 WPF 媒体类型
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using NodeOutput = AppFramework.Data.Processing.Models.NodeOutput;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 测试预览页 VM：对**编辑中未保存的图副本**按当前数据链跑一遍，用与编辑页同款的画布展示运行态，
    /// 下方图表画各节点产出（聚焦某节点时只画该节点），导出抽屉预览数据持久化节点的落盘效果。
    /// </summary>
    /// <remarks>
    /// 节点/连线数据与编辑页同源（同一份图副本），但焦点、选中、运行态、导入态全部由预览侧承载，
    /// 绝不写回 <see cref="GraphNodeViewModel"/>：预览窗非模态，与编辑页并存时写回会串状态。
    /// 自动重跑依赖 <see cref="GraphEditorViewModel.PipelineChanged"/>（参数、判定范围、分级、启停、连线都会经过
    /// <c>NotifyDirty</c>）；手动「运行」作为兜底。关闭窗口必须调用 <see cref="Dispose"/>。
    /// </remarks>
    public sealed class GraphPreviewViewModel : ViewModelBase, IDisposable
    {
        /// <summary>范围类参数键（聚焦时画到图表上作为选择区间带）</summary>
        private static readonly string[] RangeKeys = ["range", "xRange", "yRange", "detectionRange"];

        /// <summary>改参后的重跑防抖窗口（毫秒）：连续拖范围编辑器/连打数字只跑最后一次</summary>
        private const int DebounceMilliseconds = 400;

        /// <summary>取值（选择）范围叠加色：青色，与橙色判定范围带分色</summary>
        private const string RangeOverlayColor = "#13C2C2";

        /// <summary>判定范围叠加色（与取值范围区分）</summary>
        private const string JudgeOverlayColor = "#FA8C16";

        /// <summary>
        /// 节点曲线配色（稳定 8 色常量，按画布节点顺序取）。
        /// 图表色不进主题系统：换肤时曲线跟着变色会让同一张图前后对不上。
        /// </summary>
        private static readonly string[] NodePalette =
        [
            "#1677FF", "#13C2C2", "#52C41A", "#FA8C16",
            "#EB2F96", "#722ED1", "#FAD90E", "#2F54EB",
        ];

        private readonly GraphEditorViewModel _editor;
        private readonly ProcessingGraphEngine _engine;
        private readonly DispatcherTimer _debounce;

        /// <summary>导入曲线单点持有：键为数据源键，同键的多个数据源节点共享同一份曲线</summary>
        private readonly Dictionary<string, PreviewInputCurveViewModel> _inputCurves = new(StringComparer.Ordinal);

        private CancellationTokenSource? _cts;
        private GraphExecutionResult? _lastResult;
        private PreviewNodeViewModel? _selectedNode;
        private bool _isFocusMode;

        /// <summary>聚焦集合（只存 Id：节点集合重建时实例会换，存实例会指向废对象）</summary>
        private readonly HashSet<string> _focusNodeIds = new(StringComparer.Ordinal);

        private int _focusUpstreamCount;
        private int _focusDownstreamCount;
        private int _focusLinkedCount;
        private bool _isRunning;
        private bool _isAutoRerun = true;
        private bool _isExportPanelOpen;
        private bool _hasChartContent;
        private bool _disposed;
        private double _chartPanelHeight = 260;
        private string _errorText = string.Empty;
        private string _durationText = string.Empty;
        private string _overallText = string.Empty;
        private string _overallLevelText = string.Empty;
        private Brush _overallBrush = Brushes.Transparent;
        private Brush _overallBackgroundBrush = Brushes.Transparent;
        private Brush _overallLevelBackgroundBrush = Brushes.Transparent;
        private Brush _overallLevelTextBrush = Brushes.Transparent;
        private SaveButtonState _runState = SaveButtonState.Default;
        private SaveButtonState _exportState = SaveButtonState.Default;
        private SaveButtonState _saveState = SaveButtonState.Default;

        /// <summary>档案编辑 VM（保存与未保存判定的宿主；由窗口在构造后挂接，可能为 null）</summary>
        private ArchiveSettingViewModel? _archive;

        /// <summary>档案脏标记订阅（同一份图副本上的改参都会汇总到这里）</summary>
        private IDisposable? _archiveDirtySubscription;
        private string _exportFolder = string.Empty;
        private string _archiveName = string.Empty;
        private string _stationNumber = "1";
        private string _serialNumber = string.Empty;
        private bool _fullStructure = true;
        private string _exportHint = string.Empty;
        private string? _lastExportDirectory;

        /// <summary>
        /// 建立预览 VM（共享编辑器的图副本与工具注册表）。
        /// </summary>
        /// <param name="editor">画布编辑器 VM（<c>Graph</c> 即编辑中的副本）</param>
        public GraphPreviewViewModel(GraphEditorViewModel editor)
        {
            _editor = editor ?? throw new ArgumentNullException(nameof(editor));
            _engine = new ProcessingGraphEngine(editor.ToolRegistry);
            _archiveName = editor.ArchiveName;
            _exportFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            _overallText = LanguageManager.Instance["PRV_OverallNone"];

            // 每个模块数据源键一个曲线实例：导入挂到数据源节点，同键多源节点天然共享同一份曲线
            foreach (CurveOptionViewModel key in editor.SourceInputKeys)
            {
                _inputCurves[key.Value] = new PreviewInputCurveViewModel(
                    key.Value, key.Display, key.ColorHex, OnInputCurveChanged, OnInputCurveVisibilityChanged);
            }

            // 批量导出抽屉：模块能力经 is 分派（未实现 ICaseCurveAdapter 的模块按钮置灰）；
            // 末位回调给结果行内的「打开目录」—— 不传就只能干看（ReactiveCommand 内 openFolder 为 null）。
            BatchExport = new GraphBatchExportViewModel(
                editor,
                new ProcessingGraphEngine(editor.ToolRegistry),
                () => _archive?.EditingModule as ICaseCurveAdapter,
                BuildRenderSources,
                new CaseImagePipeline(),
                SnapshotInputCurves,
                BuildCurrentCaseRecord,
                OpenBatchResultFolder);

            RunCommand = ReactiveCommand.CreateFromTask(RunAsync, this.WhenAnyValue(x => x.IsRunning, running => !running));
            // 只在有未保存修改时可点：改参后由档案页的脏标记驱动
            SaveCommand = ReactiveCommand.Create(SaveToArchive, this.WhenAnyValue(x => x.HasUnsavedChanges));
            // 聚焦与选中解耦（与编辑页同一套开关语义）：选中只固定悬浮卡，链路由这三个命令显式开关
            FocusSelectionCommand = ReactiveCommand.Create(FocusSelection);
            ExitFocusCommand = ReactiveCommand.Create(ExitFocus);
            ToggleFocusCommand = ReactiveCommand.Create(ToggleFocus);
            ChooseExportFolderCommand = ReactiveCommand.Create(ChooseExportFolder);
            ExportCommand = ReactiveCommand.CreateFromTask(ExportAsync);
            OpenExportFolderCommand = ReactiveCommand.Create(OpenExportFolder);
            // 导出参数低频，收进右侧抽屉，常驻区只留「导出」一键操作
            OpenExportPanelCommand = ReactiveCommand.Create(() =>
            {
                IsExportPanelOpen = true;
            });
            CloseExportPanelCommand = ReactiveCommand.Create(() =>
            {
                IsExportPanelOpen = false;
            });
            OpenBatchExportPanelCommand = ReactiveCommand.Create(() =>
            {
                BatchExport.IsOpen = true;
            });
            CloseBatchExportPanelCommand = ReactiveCommand.Create(() =>
            {
                BatchExport.IsOpen = false;
            });

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DebounceMilliseconds) };
            _debounce.Tick += OnDebounceTick;

            SyncCanvas();
            RefreshPersistenceGroups();
            _editor.PipelineChanged += OnPipelineChanged;
            _editor.PropertyChanged += OnEditorPropertyChanged;
        }

        #region 集合与选中

        /// <summary>画布节点（顺序与编辑页一致，坐标绝对定位）</summary>
        public ObservableCollection<PreviewNodeViewModel> Nodes { get; } = [];

        /// <summary>画布连线（与编辑页同一份连接的只读包装）</summary>
        public ObservableCollection<PreviewConnectionViewModel> Connections { get; } = [];

        /// <summary>导出抽屉里的数据持久化分组（一次运行一组，未运行为空）</summary>
        public ObservableCollection<PreviewPersistenceGroupViewModel> PersistenceGroups { get; } = [];

        /// <summary>画布逻辑宽度（与编辑页同源，布局一致才能直接对照）</summary>
        public double CanvasWidth => _editor.CanvasWidth;

        /// <summary>画布逻辑高度（与编辑页同源）</summary>
        public double CanvasHeight => _editor.CanvasHeight;

        /// <summary>图表面板高度（分隔条拖动写入，重开窗口沿用）</summary>
        public double ChartPanelHeight
        {
            get => _chartPanelHeight;
            set => this.RaiseAndSetIfChanged(ref _chartPanelHeight, value);
        }

        /// <summary>
        /// 当前选中节点（null = 未选中；只决定悬浮卡与卡片描边，不再驱动图表）。
        /// 图表画哪个节点由「聚焦」决定：选中时自动聚焦会让用户没法边看链路边点别的节点。
        /// </summary>
        public PreviewNodeViewModel? SelectedNode
        {
            get => _selectedNode;
            set
            {
                if (ReferenceEquals(_selectedNode, value))
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _selectedNode, value);
                this.RaisePropertyChanged(nameof(CanFocusSelection));
                this.RaisePropertyChanged(nameof(CanToggleFocus));
                this.RaisePropertyChanged(nameof(FocusStatusText));
                RefreshFocusChain();
            }
        }

        /// <summary>图表头标题：聚焦时点名节点（多个则列出名字），未聚焦说明是整链视图</summary>
        public string ChartHeaderText => FocusCount switch
        {
            0 => LanguageManager.Instance["PRV_WholeChainChart"],
            1 => string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_FocusedNodeChartFormat"], FocusNode!.Name),
            _ => string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_MultiFocusChartFormat"], FocusCount, FocusNamesText()),
        };

        /// <summary>工具条中列状态文案：聚焦摘要 → 选中提示 → 操作引导</summary>
        public string FocusStatusText
        {
            get
            {
                if (HasFocusedNodes)
                {
                    return FocusSummary;
                }

                return _selectedNode is { } node
                    ? string.Format(CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_SelectedHintFormat"], node.Name)
                    : LanguageManager.Instance[HasNodes ? "PRV_FocusIdleHint" : "PRV_CanvasHint"];
            }
        }

        /// <summary>是否有节点（空态提示依据）</summary>
        public bool HasNodes => Nodes.Count > 0;

        /// <summary>是否有可见的导入曲线（图表空态第一态）</summary>
        public bool HasVisibleCurve => _inputCurves.Values.Any(curve => curve.HasCurve && curve.IsVisible);

        /// <summary>图例色块：判定范围（与图表叠加带同一常量，不让 XAML 里出现重复色值）</summary>
        public Brush JudgeRangeLegendBrush { get; } = PreviewTestItemState.ParseBrush(JudgeOverlayColor) ?? Brushes.Transparent;

        /// <summary>图例色块：取值（选择）范围（同上）</summary>
        public Brush ValueRangeLegendBrush { get; } = PreviewTestItemState.ParseBrush(RangeOverlayColor) ?? Brushes.Transparent;

        /// <summary>图表是否已画出内容（三态空态提示的依据，由 <see cref="BuildChartData"/> 顺手更新）</summary>
        public bool HasChartContent => _hasChartContent;

        /// <summary>图表空态提示：未导入曲线 / 未运行 / 当前节点无输出</summary>
        public string ChartEmptyHint
        {
            get
            {
                if (!HasVisibleCurve)
                {
                    return LanguageManager.Instance["PRV_EmptyChartHint"];
                }

                if (FocusCount == 1 && FocusNode is { } node)
                {
                    // 禁用的滤波/校正不加工数据：要说清「本轮不加工」而不是「没有输出」，
                    // 否则用户会以为是断链或算失败（口径与 GraphEffectiveView.IsPassThrough 一致）
                    if (node.IsPassThrough)
                    {
                        return string.Format(CultureInfo.CurrentCulture,
                            LanguageManager.Instance["PRV_ChartPassThroughHint"], node.Name);
                    }

                    return string.Format(CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_ChartNoNodeOutput"], node.Name);
                }

                if (FocusCount > 1)
                {
                    return string.Format(CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_MultiFocusChartNoOutput"], FocusCount);
                }

                return _lastResult is null
                    ? LanguageManager.Instance["PRV_ChartNotRunHint"]
                    : LanguageManager.Instance["PRV_EmptyChartHint"];
            }
        }

        #endregion

        #region 链路聚焦（开关式，锚点集合独立于选中）

        /// <summary>
        /// 聚焦模式：锁定一组锚点节点，画布上不属于其链路（各锚点的祖先 ∪ 后代）的元素淡化，
        /// 图表画全部锚点的产出。与「选中」解耦：选中只决定悬浮卡显示谁，
        /// 聚焦后点别的节点看详情不会把已聚焦的图表顶掉。
        /// </summary>
        public bool IsFocusMode
        {
            get => _isFocusMode;
            private set
            {
                if (_isFocusMode == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _isFocusMode, value);
            }
        }

        /// <summary>聚焦节点集合（按画布节点顺序给出；图表、摘要、提示条都读它）</summary>
        public IReadOnlyList<PreviewNodeViewModel> FocusedNodes
        {
            get
            {
                if (_focusNodeIds.Count == 0)
                {
                    return [];
                }

                List<PreviewNodeViewModel> focused = [];
                foreach (PreviewNodeViewModel node in Nodes)
                {
                    if (_focusNodeIds.Contains(node.Id))
                    {
                        focused.Add(node);
                    }
                }

                return focused;
            }
        }

        /// <summary>聚焦节点数量</summary>
        public int FocusCount => _focusNodeIds.Count;

        /// <summary>聚焦集合里的第一个节点（单节点文案用；集合为空时为 null）</summary>
        public PreviewNodeViewModel? FocusNode => FocusedNodes.Count > 0 ? FocusedNodes[0] : null;

        /// <summary>处于聚焦模式且集合非空（聚焦提示条与图表标题的依据）</summary>
        public bool HasFocusedNodes => IsFocusMode && FocusCount > 0;

        /// <summary>「聚焦到选中」可用性：有选中节点，且它当前不在聚焦集合里</summary>
        public bool CanFocusSelection => _selectedNode is not null && !IsNodeFocused(_selectedNode.Id);

        /// <summary>聚焦开关按钮可用性：聚焦中可退出，未聚焦则要求有选中</summary>
        public bool CanToggleFocus => IsFocusMode || _selectedNode is not null;

        /// <summary>聚焦开关按钮文案（聚焦中显示「退出聚焦」）</summary>
        public string FocusToggleText => HasFocusedNodes
            ? LanguageManager.Instance["PRV_FocusModeExit"]
            : LanguageManager.Instance["PRV_FocusMode"];

        /// <summary>
        /// 聚焦链路摘要（提示条与工具条文案）：
        /// 单节点沿用「锚点名 + 上游/下游」，多节点改为「N 个节点 · 链路共 M 个节点」。
        /// </summary>
        public string FocusSummary
        {
            get
            {
                if (!HasFocusedNodes)
                {
                    return string.Empty;
                }

                return FocusCount == 1
                    ? string.Format(CultureInfo.CurrentCulture,
                        LanguageManager.Instance["ARC_GraphFocusSummary"],
                        FocusNode!.Name,
                        _focusUpstreamCount,
                        _focusDownstreamCount)
                    : string.Format(CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_MultiFocusSummaryFormat"],
                        FocusCount,
                        _focusLinkedCount);
            }
        }

        /// <summary>该节点是否在聚焦集合里（悬浮卡按钮文案与画布描边共用）</summary>
        public bool IsNodeFocused(string nodeId) => _focusNodeIds.Contains(nodeId);

        /// <summary>聚焦到当前选中节点：用选中节点替换整个聚焦集合（空选中无动作）</summary>
        public void FocusSelection()
        {
            if (_selectedNode is not { } node)
            {
                return;
            }

            _focusNodeIds.Clear();
            _focusNodeIds.Add(node.Id);
            IsFocusMode = true;
            ApplyFocusChange();
        }

        /// <summary>
        /// 切换单个节点的聚焦状态（画布 Ctrl/Shift + 点击、悬浮卡聚焦按钮）。
        /// 加入时自动进入聚焦模式；移出最后一个节点等同于退出聚焦。
        /// </summary>
        public void ToggleFocusNode(PreviewNodeViewModel? node)
        {
            if (node is null)
            {
                return;
            }

            IsFocusMode = true;
            if (!_focusNodeIds.Remove(node.Id))
            {
                _focusNodeIds.Add(node.Id);
            }

            if (_focusNodeIds.Count == 0)
            {
                ExitFocus();
                return;
            }

            ApplyFocusChange();
        }

        /// <summary>退出聚焦（只淡化不改视口；选中保持不变，便于继续点看其它节点）</summary>
        public void ExitFocus()
        {
            if (!_isFocusMode && _focusNodeIds.Count == 0)
            {
                return;
            }

            _focusNodeIds.Clear();
            IsFocusMode = false;
            ApplyFocusChange();
        }

        /// <summary>聚焦开关（工具条按钮）：已在聚焦中则退出，否则聚焦到选中节点</summary>
        public void ToggleFocus()
        {
            if (HasFocusedNodes)
            {
                ExitFocus();
            }
            else
            {
                FocusSelection();
            }
        }

        /// <summary>一次聚焦变更的收尾：重算链路淡化 → 刷新派生属性 → 重绘图表</summary>
        private void ApplyFocusChange()
        {
            RefreshFocusChain();
            RaiseFocusState();
            RaiseChartInvalidated();
        }

        /// <summary>
        /// 聚焦相关派生属性一次性通知。
        /// IsFocusMode 由自身 setter 发通知，集合变化不会发 —— 这里负责全部依赖它们的展示属性
        /// （退出聚焦时同样要刷）。
        /// </summary>
        private void RaiseFocusState()
        {
            this.RaisePropertyChanged(nameof(FocusedNodes));
            this.RaisePropertyChanged(nameof(FocusCount));
            this.RaisePropertyChanged(nameof(FocusNode));
            this.RaisePropertyChanged(nameof(HasFocusedNodes));
            this.RaisePropertyChanged(nameof(CanFocusSelection));
            this.RaisePropertyChanged(nameof(CanToggleFocus));
            this.RaisePropertyChanged(nameof(FocusToggleText));
            this.RaisePropertyChanged(nameof(FocusSummary));
            this.RaisePropertyChanged(nameof(FocusStatusText));
            this.RaisePropertyChanged(nameof(ChartHeaderText));
            this.RaisePropertyChanged(nameof(ChartEmptyHint));
        }

        /// <summary>图表头/提示里的节点名列表（超过 4 个只列前 3 个 + 「等」）</summary>
        private string FocusNamesText()
        {
            IReadOnlyList<PreviewNodeViewModel> focused = FocusedNodes;
            string[] names = [.. focused.Take(4).Select(node => node.Name)];
            return focused.Count > 4
                ? string.Join("、", names.Take(3)) + " 等"
                : string.Join("、", names);
        }

        #endregion

        #region 运行状态与结果

        /// <summary>是否正在执行（期间禁用运行按钮）</summary>
        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isRunning, value);
                this.RaisePropertyChanged(nameof(RunStatusText));
            }
        }

        /// <summary>
        /// 「运行」按钮提交态（SaveButtonControl：Saving 转圈 / Success 对勾 / Failed 叉号）。
        /// 控件停留结束会写回 Default，故必须有公开 setter；防抖自动重跑只走 Saving → Default。
        /// </summary>
        public SaveButtonState RunState
        {
            get => _runState;
            set => this.RaiseAndSetIfChanged(ref _runState, value);
        }

        /// <summary>「导出」按钮提交态（写盘期间转圈，成功对勾 / 失败叉号）</summary>
        public SaveButtonState ExportState
        {
            get => _exportState;
            set => this.RaiseAndSetIfChanged(ref _exportState, value);
        }

        /// <summary>「保存」按钮提交态（落盘期间转圈，成功对勾 / 失败叉号）</summary>
        public SaveButtonState SaveState
        {
            get => _saveState;
            set => this.RaiseAndSetIfChanged(ref _saveState, value);
        }

        /// <summary>
        /// 是否有未保存修改：节点参数、判定范围、开关等改动的脏通知都汇总到档案页，
        /// 预览页只作为展示方（这里不维护第二份脏标记，避免两边判定不一致）。
        /// </summary>
        public bool HasUnsavedChanges => _archive?.IsDirty ?? false;

        /// <summary>
        /// 挂接档案编辑 VM（由窗口从 DI 取单例后调用）：预览页与数据链页写的是同一份编辑副本，
        /// 保存与「退出是否提示」都以档案页为准。重复挂接先解绑旧订阅。
        /// </summary>
        public void AttachArchive(ArchiveSettingViewModel archive)
        {
            ArgumentNullException.ThrowIfNull(archive);
            if (ReferenceEquals(_archive, archive))
            {
                return;
            }

            _archiveDirtySubscription?.Dispose();
            _archive = archive;
            _archiveDirtySubscription = archive.WhenAnyValue(x => x.IsDirty).Subscribe(_ =>
            {
                this.RaisePropertyChanged(nameof(HasUnsavedChanges));
            });
            this.RaisePropertyChanged(nameof(HasUnsavedChanges));
        }

        /// <summary>
        /// 立即保存（保存按钮与关窗确认共用）。
        /// </summary>
        /// <returns>true = 已落盘或本就无改动（调用方可继续关窗）；false = 校验/写盘失败。</returns>
        public bool SaveArchiveNow()
        {
            if (_archive is null || !_archive.IsDirty)
            {
                return true;
            }

            return _archive.PersistFromPreview();
        }

        /// <summary>保存按钮：落盘并给按钮落提交态</summary>
        private void SaveToArchive()
        {
            if (_archive is null)
            {
                return;
            }

            SaveState = SaveButtonState.Saving;
            SaveState = SaveArchiveNow() ? SaveButtonState.Success : SaveButtonState.Failed;
        }

        /// <summary>是否自动重跑（改参后防抖触发；关掉后只能手动运行）</summary>
        public bool IsAutoRerun
        {
            get => _isAutoRerun;
            set => this.RaiseAndSetIfChanged(ref _isAutoRerun, value);
        }

        /// <summary>运行状态文案（工具条提示：未运行 / 运行中 / 运行完成 · 耗时）</summary>
        public string RunStatusText
        {
            get
            {
                if (_isRunning)
                {
                    return LanguageManager.Instance["PRV_RunStatusRunning"];
                }

                if (_lastResult is null)
                {
                    return LanguageManager.Instance["PRV_RunStatusIdle"];
                }

                return string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_RunStatusDoneFormat"], DurationText);
            }
        }

        /// <summary>导出设置抽屉是否展开（工具条「导出设置」打开，导出成功后自动收起）</summary>
        public bool IsExportPanelOpen
        {
            get => _isExportPanelOpen;
            set => this.RaiseAndSetIfChanged(ref _isExportPanelOpen, value);
        }

        /// <summary>
        /// 批量导出抽屉 VM（选总目录→逐条取总曲线→按模块规则切段重跑→按目标结构写盘）。
        /// 与导出设置抽屉同层共存：前者是「当前预览结果一次性落盘」，后者是「一批存盘目录重算」。
        /// </summary>
        public GraphBatchExportViewModel BatchExport { get; }

        /// <summary>总结果文本（OK / NG / 未运行）</summary>
        public string OverallText
        {
            get => _overallText;
            private set => this.RaiseAndSetIfChanged(ref _overallText, value);
        }

        /// <summary>总结果文字色（顶部色块上的字：有底色时走反色，未运行时走三级灰）</summary>
        public Brush OverallBrush
        {
            get => _overallBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallBrush, value);
        }

        /// <summary>顶部总结果色块背景（OK=SuccessBrush、NG=DangerBrush、未运行=透明，与工位页同口径）</summary>
        public Brush OverallBackgroundBrush
        {
            get => _overallBackgroundBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallBackgroundBrush, value);
        }

        /// <summary>
        /// 是否预留总等级块（由输出管理的「总等级来源」决定：来源项存在、启用且未隐藏）：
        /// 与工位页同口径——不随本轮结果变化，避免测试结果到达前后布局跳变。
        /// </summary>
        public bool HasOverallLevel
        {
            get
            {
                ProcessingGraphDefinition graph = _editor.Graph;
                if (string.IsNullOrEmpty(graph.OverallLevelSourceId))
                {
                    return false;
                }

                return graph.Nodes.Any(node => node.Kind == NodeKind.Output && node.Enabled && !node.IsHidden
                    && string.Equals(node.Id, graph.OverallLevelSourceId, StringComparison.Ordinal));
            }
        }

        /// <summary>顶部总等级色块背景（命中分级 BackgroundColor；未配置/解析失败=透明走中性描边）</summary>
        public Brush OverallLevelBackgroundBrush
        {
            get => _overallLevelBackgroundBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallLevelBackgroundBrush, value);
        }

        /// <summary>顶部总等级文字色（命中分级 Color；未配置回退主文本色，未运行回退次要文本色）</summary>
        public Brush OverallLevelTextBrush
        {
            get => _overallLevelTextBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallLevelTextBrush, value);
        }

        /// <summary>总等级文本（无等级来源/未命中为「-」）</summary>
        public string OverallLevelText
        {
            get => _overallLevelText;
            private set => this.RaiseAndSetIfChanged(ref _overallLevelText, value);
        }

        /// <summary>耗时文本</summary>
        public string DurationText
        {
            get => _durationText;
            private set => this.RaiseAndSetIfChanged(ref _durationText, value);
        }

        /// <summary>错误/提示文本（图校验错误、节点失败、无输入曲线等）</summary>
        public string ErrorText
        {
            get => _errorText;
            private set
            {
                this.RaiseAndSetIfChanged(ref _errorText, value);
                this.RaisePropertyChanged(nameof(HasError));
            }
        }

        /// <summary>存在错误/提示</summary>
        public bool HasError => _errorText.Length > 0;

        /// <summary>是否有可导出的运行结果</summary>
        public bool HasResult => _lastResult is not null;

        #endregion

        #region 导出参数

        /// <summary>导出根目录（完整复刻模式下作为存档根路径；仅 run 目录模式下即目标目录）</summary>
        public string ExportFolder
        {
            get => _exportFolder;
            private set
            {
                this.RaiseAndSetIfChanged(ref _exportFolder, value);
                this.RaisePropertyChanged(nameof(ExportTargetPath));
            }
        }

        /// <summary>档案名（导出目录第一层；默认取当前档案名）</summary>
        public string ArchiveName
        {
            get => _archiveName;
            set
            {
                this.RaiseAndSetIfChanged(ref _archiveName, value ?? string.Empty);
                this.RaisePropertyChanged(nameof(ExportTargetPath));
            }
        }

        /// <summary>工位号（完整复刻模式下决定「N#工位」目录；非法值回落 1）</summary>
        public string StationNumber
        {
            get => _stationNumber;
            set
            {
                this.RaiseAndSetIfChanged(ref _stationNumber, value ?? string.Empty);
                this.RaisePropertyChanged(nameof(ExportTargetPath));
            }
        }

        /// <summary>产品序列号（空=用完成时间戳兜底，与实时存盘同口径）</summary>
        public string SerialNumber
        {
            get => _serialNumber;
            set
            {
                this.RaiseAndSetIfChanged(ref _serialNumber, value ?? string.Empty);
                this.RaisePropertyChanged(nameof(ExportTargetPath));
            }
        }

        /// <summary>是否完整复刻存盘结构（关闭则直接写进所选目录，只产出 run 目录下的内容）</summary>
        public bool FullStructure
        {
            get => _fullStructure;
            set => this.RaiseAndSetIfChanged(ref _fullStructure, value);
        }

        /// <summary>
        /// 落盘目标路径（只读展示，让用户一眼看清这次导出会落在哪）：
        /// 完整复刻模式 = {根}\{档案}\{yyyy}\{MM}\{dd}\{N}#工位\测试结果\{SN}，否则 = {所选目录}\{SN}。
        /// </summary>
        public string ExportTargetPath
        {
            get
            {
                int station = StationValue();
                string serial = string.IsNullOrWhiteSpace(SerialNumber) ? "-" : SerialNumber.Trim();
                try
                {
                    string root = FullStructure
                        ? TestDataFileWriter.BuildRunBasePath(ExportFolder, ArchiveName, station, DateTime.Now)
                        : ExportFolder;
                    return Path.Combine(root, serial);
                }
                catch (ArgumentException)
                {
                    // 非法字符：只读展示降级为根目录，真正的校验在导出时做
                    return ExportFolder;
                }
            }
        }

        /// <summary>导出结果提示（成功路径或失败原因）</summary>
        public string ExportHint
        {
            get => _exportHint;
            private set
            {
                this.RaiseAndSetIfChanged(ref _exportHint, value);
                this.RaisePropertyChanged(nameof(HasExportHint));
            }
        }

        /// <summary>有导出结果提示</summary>
        public bool HasExportHint => _exportHint.Length > 0;

        /// <summary>是否有可打开的导出目录</summary>
        public bool CanOpenExportFolder => !string.IsNullOrEmpty(_lastExportDirectory);

        /// <summary>是否有数据持久化分组（无持久化节点时抽屉给空态提示）</summary>
        public bool HasPersistenceGroups => PersistenceGroups.Count > 0;

        #endregion

        #region 命令

        /// <summary>运行一次（手动兜底）</summary>
        public ReactiveCommand<RxVoid, RxVoid> RunCommand { get; }

        /// <summary>保存预览页里的改动（直接落盘当前档案，不必回数据链页再存一次）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }

        /// <summary>聚焦到当前选中节点（聚焦中换锚点）</summary>
        public ReactiveCommand<RxVoid, RxVoid> FocusSelectionCommand { get; }

        /// <summary>退出聚焦（图表回整链视图，选中保留）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExitFocusCommand { get; }

        /// <summary>聚焦开关（工具栏按钮）：未聚焦时聚焦到选中，聚焦中退出</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleFocusCommand { get; }

        /// <summary>选择导出目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> ChooseExportFolderCommand { get; }

        /// <summary>按存盘结构导出当前预览结果</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportCommand { get; }

        /// <summary>打开上次导出目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenExportFolderCommand { get; }

        /// <summary>展开导出设置抽屉</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenExportPanelCommand { get; }

        /// <summary>收起导出设置抽屉</summary>
        public ReactiveCommand<RxVoid, RxVoid> CloseExportPanelCommand { get; }

        /// <summary>展开批量导出抽屉</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenBatchExportPanelCommand { get; }

        /// <summary>收起批量导出抽屉</summary>
        public ReactiveCommand<RxVoid, RxVoid> CloseBatchExportPanelCommand { get; }

        #endregion

        /// <summary>图表数据失效通知（运行完成、聚焦切换、快捷改参后触发；由窗口重绘）</summary>
        public event EventHandler? ChartInvalidated;

        /// <summary>图表截图提供者（导出时抓当前图表 PNG；由窗口挂接）</summary>
        public Func<byte[]?>? ChartImageProvider { get; set; }

        /// <summary>
        /// 打开节点编辑大窗的回调（由预览窗在构造后赋值：窗口创建属视图职责）。
        /// 必须由预览窗自己开：借用编辑页的回调时大窗的 Owner 是编辑页宿主窗，
        /// 会被本窗（非模态置顶）盖在后面，表象就是「双击没反应」。
        /// </summary>
        public Action<PreviewNodeViewModel>? RequestedNodeEditor { get; set; }

        /// <summary>预览宿主窗激活态（窗口 Activated/Deactivated 时写入，驱动悬浮卡隐退）</summary>
        public void SetWindowActive(bool active)
        {
            foreach (PreviewNodeViewModel node in Nodes)
            {
                node.SetWindowActive(active);
            }
        }

        #region 运行

        /// <summary>手动运行一次（给「运行」按钮落提交态反馈）</summary>
        public Task RunAsync() => RunAsync(true);

        /// <summary>
        /// 按当前图与已导入曲线执行一次；后到请求取消前一请求。
        /// 没有任何输入曲线时不执行、不清空已有徽章，只提示「先导入曲线」。
        /// </summary>
        /// <param name="feedback">
        /// 是否给按钮落 Success/Failed 反馈：手动运行传 true；防抖自动重跑传 false（只走 Saving → Default，
        /// 否则每改一次参数就闪一次对勾）。
        /// </param>
        public async Task RunAsync(bool feedback)
        {
            if (_disposed)
            {
                return;
            }

            _cts?.Cancel();
            _cts?.Dispose();
            CancellationTokenSource cts = new();
            _cts = cts;
            CancellationToken token = cts.Token;

            // 曲线字典从单点缓存组装：数据源节点挂的实例与执行入参是同一份
            Dictionary<string, CurveData> curves = [];
            foreach ((string key, PreviewInputCurveViewModel row) in _inputCurves)
            {
                if (row.HasCurve)
                {
                    curves[key] = row.Curve!;
                }
            }

            // 缺 Total 但模块能按段拼回时补上（与「按当前曲线导出」同一口径）：
            // 老结构源数据只有一条总曲线，导入时往往只填了去程/回程，不补就会让引用 Total 的
            // 曲线输出/持久化/测试项白报一次「缺 Total」，而结果其实是完整可用的。
            if (_archive?.EditingModule is ICaseCurveAdapter adapter
                && (!curves.TryGetValue(adapter.TotalSourceKey, out CurveData? total) || total is null || total.IsEmpty)
                && adapter.TryMergeInputs(curves, out CurveData? merged, out _)
                && merged is { Count: > 0 })
            {
                curves[adapter.TotalSourceKey] = merged;
            }

            if (curves.Count == 0)
            {
                ErrorText = LanguageManager.Instance["PRV_NoInputCurve"];
                RunState = feedback ? SaveButtonState.Failed : SaveButtonState.Default;
                this.RaisePropertyChanged(nameof(ChartEmptyHint));
                RaiseChartInvalidated();
                return;
            }

            IsRunning = true;
            RunState = SaveButtonState.Saving;
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                ProcessingGraphDefinition graph = _editor.Graph;
                GraphExecutionResult result = await Task.Run(() => _engine.Execute(graph, curves, token), token);
                if (token.IsCancellationRequested || !ReferenceEquals(_cts, cts))
                {
                    return;
                }

                stopwatch.Stop();
                ApplyResult(result, stopwatch.Elapsed);
                // 对勾只代表「跑完且无错误」；OK/NG 是顶部结果带的职责，不混进按钮状态
                RunState = feedback
                    ? (ErrorText.Length == 0 ? SaveButtonState.Success : SaveButtonState.Failed)
                    : SaveButtonState.Default;
            }
            catch (OperationCanceledException)
            {
                // 后到请求取消前一请求：静默丢弃
            }
            catch (Exception ex)
            {
                ResetResult();
                ErrorText = string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_RunFailed"], ex.Message);
                AppLogger.Error($"Failed to run graph preview: {ex.Message}", ex, category: LogCategory.UserAction);
                RunState = feedback ? SaveButtonState.Failed : SaveButtonState.Default;
                RaiseResultFlags();
                RaiseChartInvalidated();
            }
            finally
            {
                if (ReferenceEquals(_cts, cts))
                {
                    IsRunning = false;
                    // 漏网异常兜底：仍停在 Saving 就补置 Failed，按钮不永久转圈
                    if (RunState == SaveButtonState.Saving)
                    {
                        RunState = SaveButtonState.Failed;
                    }
                }
            }
        }

        /// <summary>把画布徽章与顶部结果带清到「未运行」态（执行异常路径用）</summary>
        private void ResetResult()
        {
            _lastResult = null;
            foreach (PreviewNodeViewModel node in Nodes)
            {
                node.ResetRun();
            }

            PersistenceGroups.Clear();
            this.RaisePropertyChanged(nameof(HasPersistenceGroups));
            OverallText = LanguageManager.Instance["PRV_OverallNone"];
            OverallBrush = PreviewTestItemState.ThemeBrush("TextTertiaryBrush");
            OverallBackgroundBrush = Brushes.Transparent;
            OverallLevelText = "-";
            OverallLevelBackgroundBrush = Brushes.Transparent;
            OverallLevelTextBrush = PreviewTestItemState.ThemeBrush("SecondaryTextBrush");
            DurationText = string.Empty;
        }

        /// <summary>把执行结果落到节点徽章、顶部结果带与导出分组</summary>
        private void ApplyResult(GraphExecutionResult result, TimeSpan elapsed)
        {
            _lastResult = result;

            Dictionary<string, NodeExecutionResult> nodeResults = new(StringComparer.Ordinal);
            foreach (NodeExecutionResult node in result.NodeResults)
            {
                nodeResults[node.NodeId] = node;
            }

            ILookup<string, TestItemResult> itemsByNode = result.ItemResults.ToLookup(item => item.NodeId, StringComparer.Ordinal);
            foreach (PreviewNodeViewModel node in Nodes)
            {
                List<TestItemResult> items = [.. itemsByNode[node.Id]];
                node.ApplyRun(
                    nodeResults.TryGetValue(node.Id, out NodeExecutionResult? nodeResult) ? nodeResult : null,
                    items.Count > 0 ? items : null);
            }

            bool empty = result.IsEmptyCurve || result.ItemResults.Count == 0;
            OverallText = empty
                ? LanguageManager.Instance["PRV_OverallNone"]
                : result.OverallOk
                    ? LanguageManager.Instance["PRV_OverallOk"]
                    : LanguageManager.Instance["PRV_OverallNg"];
            OverallBrush = empty
                ? PreviewTestItemState.ThemeBrush("TextTertiaryBrush")
                : PreviewTestItemState.ThemeBrush("ReverseTextBrush");
            OverallBackgroundBrush = empty
                ? Brushes.Transparent
                : PreviewTestItemState.ThemeBrush(result.OverallOk ? "SuccessBrush" : "DangerBrush");
            OverallLevelText = string.IsNullOrEmpty(result.OverallLevel) ? "-" : result.OverallLevel!;
            OverallLevelBackgroundBrush = PreviewTestItemState.ParseBrush(result.OverallLevelBackgroundColor) ?? Brushes.Transparent;
            OverallLevelTextBrush = PreviewTestItemState.ParseBrush(result.OverallLevelTextColor)
                ?? PreviewTestItemState.ThemeBrush("PrimaryTextBrush");
            DurationText = string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_DurationFormat"], elapsed.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture));
            ErrorText = CollectErrors(result);
            RefreshPersistenceGroups();
            RaiseResultFlags();
            RaiseChartInvalidated();
        }

        /// <summary>汇总图级校验错误 + 节点执行失败 + 测试项计算失败（去重保序）</summary>
        private static string CollectErrors(GraphExecutionResult result)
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

            return string.Join(Environment.NewLine, parts.Distinct(StringComparer.Ordinal));
        }

        /// <summary>结果相关可见性/状态一次性通知</summary>
        private void RaiseResultFlags()
        {
            this.RaisePropertyChanged(nameof(HasResult));
            this.RaisePropertyChanged(nameof(RunStatusText));
            this.RaisePropertyChanged(nameof(HasOverallLevel));
            this.RaisePropertyChanged(nameof(ChartEmptyHint));
        }

        /// <summary>输入曲线导入/清除后的通知（防抖重跑）</summary>
        private void OnInputCurveChanged()
        {
            this.RaisePropertyChanged(nameof(HasVisibleCurve));
            this.RaisePropertyChanged(nameof(ChartEmptyHint));
            RequestRerun();
        }

        /// <summary>曲线显隐切换：只请求重绘（隐藏不改变执行输入）</summary>
        private void OnInputCurveVisibilityChanged()
        {
            this.RaisePropertyChanged(nameof(HasVisibleCurve));
            this.RaisePropertyChanged(nameof(ChartEmptyHint));
            RaiseChartInvalidated();
        }

        /// <summary>管线变更（参数/范围/分级/启停/连线）：对齐画布集合 + 防抖重跑</summary>
        private void OnPipelineChanged(object? sender, EventArgs e)
        {
            SyncCanvas();
            RequestRerun();
        }

        /// <summary>编辑器画布尺寸变化（节点拖出边界会外扩）→ 预览画布同步</summary>
        private void OnEditorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(GraphEditorViewModel.CanvasWidth):
                    this.RaisePropertyChanged(nameof(CanvasWidth));
                    break;
                case nameof(GraphEditorViewModel.CanvasHeight):
                    this.RaisePropertyChanged(nameof(CanvasHeight));
                    break;
            }
        }

        /// <summary>触发一次防抖重跑（关掉自动重跑时只提示状态）</summary>
        private void RequestRerun()
        {
            if (_disposed || !IsAutoRerun)
            {
                return;
            }

            _debounce.Stop();
            _debounce.Start();
        }

        private void OnDebounceTick(object? sender, EventArgs e)
        {
            _debounce.Stop();
            // 自动重跑不落按钮结果态（只转圈后复位），否则连续改参会每秒闪几次对勾
            _ = RunAsync(false);
        }

        #endregion

        #region 画布集合与聚焦

        /// <summary>
        /// 把画布集合与编辑器的图副本对齐：节点/连线只在结构变化时增删，
        /// 改参数引发的 <c>PipelineChanged</c> 不会整画布重建（否则每敲一个字符卡片都闪一下）。
        /// </summary>
        private void SyncCanvas()
        {
            SyncNodes();
            SyncConnections();
        }

        private void SyncNodes()
        {
            List<GraphNodeViewModel> target = [.. _editor.Nodes];
            bool same = Nodes.Count == target.Count;
            for (int i = 0; same && i < target.Count; i++)
            {
                same = string.Equals(Nodes[i].Id, target[i].Id, StringComparison.Ordinal);
            }

            if (!same)
            {
                string? keepId = _selectedNode?.Id;
                foreach (PreviewNodeViewModel node in Nodes)
                {
                    node.Dispose();
                }

                Nodes.Clear();
                foreach (GraphNodeViewModel node in target)
                {
                    // 第三个回调让悬浮卡的「加入/移出聚焦」按钮直达集合，不必再绕一层事件
                    Nodes.Add(new PreviewNodeViewModel(node, OpenNodeEditorFor, ToggleFocusNode));
                }

                PreviewNodeViewModel? restored = keepId is null
                    ? null
                    : Nodes.FirstOrDefault(node => string.Equals(node.Id, keepId, StringComparison.Ordinal));
                if (!ReferenceEquals(restored, _selectedNode))
                {
                    _selectedNode = restored;
                    this.RaisePropertyChanged(nameof(SelectedNode));
                }

                this.RaisePropertyChanged(nameof(HasNodes));
                // 新实例的 IsSelected/淡化态都是默认值，按当前选中与聚焦锚点重新着色；
                // 聚焦集合照旧保留整份（只存 Id，跨实例天然有效），锚点全部失效时静默退出聚焦
                RefreshFocusChain();
                RaiseFocusState();
                RaiseChartInvalidated();
            }

            // 数据源节点挂导入曲线：同键多源节点共享同一份实例（悬浮卡提示「共享」）
            Dictionary<string, int> keyUsage = new(StringComparer.Ordinal);
            foreach (PreviewNodeViewModel node in Nodes)
            {
                if (node.IsSource && node.Node.InputKey is { Length: > 0 } usedKey)
                {
                    keyUsage[usedKey] = keyUsage.TryGetValue(usedKey, out int count) ? count + 1 : 1;
                }
            }

            foreach (PreviewNodeViewModel node in Nodes)
            {
                if (!node.IsSource)
                {
                    continue;
                }

                string? key = node.Node.InputKey;
                node.SetInputCurve(key is not null && _inputCurves.TryGetValue(key, out PreviewInputCurveViewModel? curve)
                    ? curve
                    : null);
                node.SetSharedCurve(key is not null && keyUsage.TryGetValue(key, out int usage) && usage > 1);
            }
        }

        private void SyncConnections()
        {
            List<GraphConnectionViewModel> target = [.. _editor.Connections];
            bool same = Connections.Count == target.Count;
            for (int i = 0; same && i < target.Count; i++)
            {
                same = ReferenceEquals(Connections[i].Connection, target[i]);
            }

            if (same)
            {
                return;
            }

            foreach (PreviewConnectionViewModel connection in Connections)
            {
                connection.Dispose();
            }

            Connections.Clear();
            foreach (GraphConnectionViewModel connection in target)
            {
                Connections.Add(new PreviewConnectionViewModel(connection));
            }

            RefreshFocusChain();
        }

        /// <summary>
        /// 重算画布观感：选中态按当前选中节点写回（卡片描边 + 悬浮卡固定），
        /// 链路淡化只在聚焦模式下按锚点集合算（每个锚点的祖先 ∪ 自身 ∪ 后代取并集）。
        /// 只看画布显示，不影响执行（与编辑页同一套 BFS 口径，但写在预览侧自有字段上）。
        /// </summary>
        private void RefreshFocusChain()
        {
            string? selectedId = _selectedNode?.Id;

            // 选中态在预览侧独占一份：卡片主色描边与悬浮卡「固定 + 开放交互」都读 IsSelected。
            // 包装 VM 的 IsSelected 是自有字段，不写回图副本（编辑页选中不受预览点选影响）。
            foreach (PreviewNodeViewModel node in Nodes)
            {
                node.IsSelected = selectedId is not null
                    && string.Equals(node.Id, selectedId, StringComparison.Ordinal);
            }

            // 先剔除已不在画布上的锚点（删节点/撤销/重载），避免停留在淡化整张画布的状态
            if (_focusNodeIds.Count > 0)
            {
                _focusNodeIds.RemoveWhere(id =>
                    !Nodes.Any(node => string.Equals(node.Id, id, StringComparison.Ordinal)));

                if (_focusNodeIds.Count == 0 && _isFocusMode)
                {
                    IsFocusMode = false;
                }
            }

            // 选中不驱动链路：未聚焦（或锚点已失效）时全部复位到正常观感
            if (!HasFocusedNodes)
            {
                foreach (PreviewNodeViewModel node in Nodes)
                {
                    node.IsFocusDimmed = false;
                    node.SetFocusAnchor(false);
                }

                foreach (PreviewConnectionViewModel connection in Connections)
                {
                    connection.IsFocusChain = false;
                    connection.IsFocusDimmed = false;
                }

                _focusUpstreamCount = 0;
                _focusDownstreamCount = 0;
                _focusLinkedCount = 0;
                this.RaisePropertyChanged(nameof(FocusSummary));
                return;
            }

            Dictionary<string, List<string>> downstream = new(StringComparer.Ordinal);
            Dictionary<string, List<string>> upstream = new(StringComparer.Ordinal);
            foreach (PreviewConnectionViewModel connection in Connections)
            {
                AddNeighbor(downstream, connection.FromNodeId, connection.ToNodeId);
                AddNeighbor(upstream, connection.ToNodeId, connection.FromNodeId);
            }

            // 多锚点：链路 = 各锚点「祖先 ∪ 自身 ∪ 后代」的并集；
            // 上下游计数只在单锚点时才有语义，多锚点时界面改用「链路共 N 个节点」
            HashSet<string> ancestors = new(StringComparer.Ordinal);
            HashSet<string> descendants = new(StringComparer.Ordinal);
            HashSet<string> related = new(StringComparer.Ordinal);
            foreach (PreviewNodeViewModel anchor in FocusedNodes)
            {
                HashSet<string> anchorUpstream = [anchor.Id];
                CollectReachable(anchor.Id, upstream, anchorUpstream);
                HashSet<string> anchorDownstream = [anchor.Id];
                CollectReachable(anchor.Id, downstream, anchorDownstream);

                ancestors.UnionWith(anchorUpstream);
                descendants.UnionWith(anchorDownstream);
                related.UnionWith(anchorUpstream);
                related.UnionWith(anchorDownstream);
            }

            foreach (PreviewNodeViewModel node in Nodes)
            {
                node.IsFocusDimmed = !related.Contains(node.Id);
                node.SetFocusAnchor(_focusNodeIds.Contains(node.Id));
            }

            foreach (PreviewConnectionViewModel connection in Connections)
            {
                // 两端都在链路内的边才算链路：链路外节点仍可见，只是不参与当前走向
                bool inChain = related.Contains(connection.FromNodeId) && related.Contains(connection.ToNodeId);
                connection.IsFocusChain = inChain;
                connection.IsFocusDimmed = !inChain;
            }

            _focusLinkedCount = related.Count;
            _focusUpstreamCount = Math.Max(0, ancestors.Count - _focusNodeIds.Count);
            _focusDownstreamCount = Math.Max(0, descendants.Count - _focusNodeIds.Count);
            this.RaisePropertyChanged(nameof(FocusSummary));
        }

        private static void AddNeighbor(Dictionary<string, List<string>> adjacency, string fromId, string toId)
        {
            if (!adjacency.TryGetValue(fromId, out List<string>? neighbors))
            {
                neighbors = [];
                adjacency[fromId] = neighbors;
            }

            neighbors.Add(toId);
        }

        private static void CollectReachable(string startId, Dictionary<string, List<string>> adjacency, HashSet<string> visited)
        {
            Queue<string> queue = new();
            queue.Enqueue(startId);
            while (queue.Count > 0)
            {
                string current = queue.Dequeue();
                if (!adjacency.TryGetValue(current, out List<string>? neighbors))
                {
                    continue;
                }

                foreach (string next in neighbors)
                {
                    if (visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
        }

        /// <summary>悬浮卡「打开节点编辑」与画布双击共用：开窗期间该卡隐退，关闭后重跑一次以刷新结果</summary>
        private void OpenNodeEditorFor(PreviewNodeViewModel node)
        {
            foreach (PreviewNodeViewModel item in Nodes)
            {
                item.SetEditorOpen(ReferenceEquals(item, node));
            }

            try
            {
                RequestedNodeEditor?.Invoke(node);
                _ = RunAsync();
            }
            finally
            {
                node.SetEditorOpen(false);
            }
        }

        /// <summary>按节点 Id 选中（图外反选/联动用；只定位悬浮卡，不改聚焦）</summary>
        public void SelectNodeById(string? nodeId)
        {
            if (string.IsNullOrEmpty(nodeId))
            {
                return;
            }

            SelectedNode = Nodes.FirstOrDefault(node => string.Equals(node.Id, nodeId, StringComparison.Ordinal))
                ?? SelectedNode;
        }

        #endregion

        #region 持久化分组

        /// <summary>按本轮结果的持久化请求重建导出分组（组头 = 节点名）</summary>
        private void RefreshPersistenceGroups()
        {
            PersistenceGroups.Clear();
            if (_lastResult is { } result)
            {
                foreach (PersistenceRequest request in result.PersistenceRequests)
                {
                    List<PreviewPersistenceEntryViewModel> entries =
                        [.. request.Entries.Select(entry => new PreviewPersistenceEntryViewModel(entry))];
                    PersistenceGroups.Add(new PreviewPersistenceGroupViewModel(request.NodeName, entries));
                }
            }

            this.RaisePropertyChanged(nameof(HasPersistenceGroups));
            this.RaisePropertyChanged(nameof(ExportTargetPath));
        }

        #endregion

        #region 图表数据

        /// <summary>
        /// 组装一次重绘所需的全部图表元素：
        /// 未聚焦 = 导入曲线 + 全链输出曲线/包络 + 输出项标点（不画区间带，多条叠加会互相盖住）；
        /// 聚焦 = 逐个锚点画各自产出（数据源画导入曲线、处理节点画输出曲线/点集与范围带、输出节点画判定点与
        /// 范围带、曲线输出画曲线与判定包络、持久化画其直连上游的曲线），合并后再按内容 X 区间收窄视图。
        /// </summary>
        internal PreviewChartData BuildChartData()
        {
            PreviewChartData data = new();

            // 多锚点：各画各的（key 带节点命名空间，互不顶替），窗口按合并后的内容算一次
            IReadOnlyList<PreviewNodeViewModel> focused = FocusedNodes;
            if (focused.Count > 0)
            {
                foreach (PreviewNodeViewModel node in focused)
                {
                    AppendFocusedNode(data, node);
                }

                ApplyFocusedWindow(data);
            }
            else
            {
                AppendInputCurves(data);
                if (_lastResult is { } result)
                {
                    AppendAllNodeOutputs(data, result);
                    AppendAllItemMarkers(data, result);
                }
            }

            UpdateChartContentState(data);
            return data;
        }

        /// <summary>所有已导入且可见的导入曲线（未聚焦视图与数据源聚焦共用）</summary>
        private void AppendInputCurves(PreviewChartData data)
        {
            foreach (PreviewInputCurveViewModel curve in _inputCurves.Values)
            {
                if (curve.HasCurve && curve.IsVisible)
                {
                    data.Curves.Add(new PreviewCurveLine(
                        $"in:{curve.Key}", curve.Curve!.X, curve.Curve.Y, curve.ColorHex, curve.Display, false));
                }
            }
        }

        /// <summary>未聚焦：全部成功节点的输出曲线/点集 + 曲线输出节点的包络（仅显示开关打开时）</summary>
        private void AppendAllNodeOutputs(PreviewChartData data, GraphExecutionResult result)
        {
            foreach (NodeExecutionResult node in result.NodeResults)
            {
                if (!node.IsSuccess || node.Output is not { } output)
                {
                    continue;
                }

                // 禁用的滤波/校正节点只做透传（详见 GraphEffectiveView.IsPassThrough）：它的「输出」就是上游原样数据，
                // 画出来是一条与上游完全重合的重复线（只是换个颜色），看着反而像「禁用了还在滤波」，整链视图不为它出图
                if (FindPreviewNode(node.NodeId) is { IsPassThrough: true })
                {
                    continue;
                }

                // 曲线输出节点关掉「显示到界面」后整链视图也不画它的曲线（与聚焦视图同一口径）
                bool curveHidden = FindPreviewNode(node.NodeId) is { IsCurveDisplay: true, ShowOnChart: false };
                if (!curveHidden && output.Curve is { Count: > 0 } curve)
                {
                    data.Curves.Add(new PreviewCurveLine(
                        $"node:{node.NodeId}", curve.X, curve.Y, NodeColor(node.NodeId), node.Name, false));
                }

                AppendNodePoints(data, $"pt:{node.NodeId}", node.Name, NodeColor(node.NodeId), output);
            }

            foreach (CurveDisplayRequest request in result.CurveDisplayRequests)
            {
                int index = 0;
                foreach (CurveDisplayEntry entry in request.Entries)
                {
                    if (!entry.ShowOnChart || entry.Curve is not { Count: > 0 } || entry.Envelope is not { } envelope)
                    {
                        index++;
                        continue;
                    }

                    string color = NodeColor(request.NodeId);
                    AddCurve(data, $"envup:{request.NodeId}:{index}", envelope.UpperX, envelope.UpperY, color,
                        LegendText(request.NodeName, "PRV_LegendEnvelopeUpper"));
                    AddCurve(data, $"envlow:{request.NodeId}:{index}", envelope.LowerX, envelope.LowerY, color,
                        LegendText(request.NodeName, "PRV_LegendEnvelopeLower"));
                    index++;
                }
            }
        }

        /// <summary>未聚焦：输出节点测试项的标点（隐藏项不画）</summary>
        private static void AppendAllItemMarkers(PreviewChartData data, GraphExecutionResult result)
        {
            foreach (TestItemResult item in result.ItemResults)
            {
                AddItemMarker(data, item, $"{item.ItemName}");
            }
        }

        /// <summary>按聚焦节点的分区选择画法</summary>
        private void AppendFocusedNode(PreviewChartData data, PreviewNodeViewModel node)
        {
            switch (node.Kind)
            {
                case NodeKind.Source:
                    AppendSourceFocus(data, node);
                    break;
                case NodeKind.Output:
                    AppendOutputFocus(data, node);
                    break;
                case NodeKind.Persistence:
                    AppendPersistenceFocus(data, node);
                    break;
                case NodeKind.PostOutput:
                    AppendCurveOutputFocus(data, node);
                    break;
                default:
                    AppendProcessingFocus(data, node);
                    break;
            }
        }

        /// <summary>数据源：只画该键的导入曲线</summary>
        private static void AppendSourceFocus(PreviewChartData data, PreviewNodeViewModel node)
        {
            if (node.InputCurve is not { } curve || !curve.HasCurve || !curve.IsVisible)
            {
                return;
            }

            data.Curves.Add(new PreviewCurveLine(
                $"{FocusKey(node.Id)}source", curve.Curve!.X, curve.Curve.Y, curve.ColorHex, curve.Display, false));
        }

        /// <summary>处理节点（输入适配器/算法/校正）：输出曲线 + 工具范围参数叠加</summary>
        private void AppendProcessingFocus(PreviewChartData data, PreviewNodeViewModel node)
        {
            // 禁用（透传）的滤波/校正不加工数据：既不画「输出曲线」（它就是上游曲线的重合副本），
            // 也不叠加工具参数范围——那些参数本轮根本没生效，画上去等于谎报「已滤波/已校正」
            if (node.IsPassThrough)
            {
                return;
            }

            string key = FocusKey(node.Id);
            string color = NodeColor(node.Id);
            NodeOutput? output = TryFindNodeOutput(node.Id);
            if (output is { Curve: { Count: > 0 } curve })
            {
                data.Curves.Add(new PreviewCurveLine(
                    $"{key}curve", curve.X, curve.Y, color, node.Name, false));
            }

            // 找点类算法只产点不产曲线：点型输出同样要能预览（两者都有时都画）
            if (output is not null)
            {
                AppendNodePoints(data, $"{key}pt", node.Name, color, output);
            }

            foreach (ToolParameterItemViewModel item in node.Node.ParameterItems)
            {
                if (!item.IsVisible || !item.IsRangeParam
                    || !RangeKeys.Contains(item.Descriptor.Key, StringComparer.Ordinal))
                {
                    continue;
                }

                bool onXAxis = IsRangeOnXAxis(node.Node, item.Descriptor.Key);
                AppendRangeOverlay(data, $"{key}{item.Descriptor.Key}", item.TextValue, !onXAxis,
                    RangeOverlayColor, $"{node.Name} · {item.DisplayName}");
            }
        }

        /// <summary>
        /// 曲线输出：曲线 + 判定包络（结果包络优先，缺失时按参数现算）。
        /// 两个开关分别管一段：「显示到界面」关掉则曲线与包络都不画，「显示包络」关掉则只画曲线。
        /// </summary>
        private void AppendCurveOutputFocus(PreviewChartData data, PreviewNodeViewModel node)
        {
            if (!node.ShowOnChart)
            {
                return;
            }

            string key = FocusKey(node.Id);
            string color = NodeColor(node.Id);
            if (TryFindNodeOutput(node.Id) is { Curve: { Count: > 0 } curve })
            {
                data.Curves.Add(new PreviewCurveLine($"{key}curve", curve.X, curve.Y, color, node.Name, false));
            }

            if (!node.ShowEnvelope)
            {
                return;
            }

            if (TryFindResultEnvelope(node.Id) is { } envelope)
            {
                // 包络线走虚线并优先用条目配置色：与主曲线同色时也能看出这是上下限
                string envelopeColor = envelope.Color ?? color;
                AddCurve(data, $"{key}envup", envelope.UpperX, envelope.UpperY, envelopeColor,
                    LegendText(node.Name, "PRV_LegendEnvelopeUpper"));
                AddCurve(data, $"{key}envlow", envelope.LowerX, envelope.LowerY, envelopeColor,
                    LegendText(node.Name, "PRV_LegendEnvelopeLower"));
                return;
            }

            if (PreviewEnvelopeBuilder.Build(node.Node.Node) is not { } built)
            {
                return;
            }

            string builtColor = string.IsNullOrWhiteSpace(built.Color) ? color : built.Color!;
            if (built.StdX is { Length: > 0 } stdX && built.StdY is { Length: > 0 } stdY)
            {
                data.Curves.Add(new PreviewCurveLine($"{key}envstd", stdX, stdY, builtColor,
                    LegendText(node.Name, "PRV_LegendEnvelopeCenter"), false));
            }

            AddCurve(data, $"{key}envup", built.UpperX, built.UpperY, builtColor,
                LegendText(node.Name, "PRV_LegendEnvelopeUpper"));
            AddCurve(data, $"{key}envlow", built.LowerX, built.LowerY, builtColor,
                LegendText(node.Name, "PRV_LegendEnvelopeLower"));

            // 容差带预览：上下限各偏移 tolerance 画一条更浅的虚线（只做可视化，不参与判定）
            double tolerance = ReadDouble(node.Node.Node, "tolerance");
            if (tolerance > 0)
            {
                if (built.UpperY is { Length: > 0 } upY && built.UpperX is { Length: > 0 } upX)
                {
                    AddCurve(data, $"{key}envuptol", upX, Offset(upY, tolerance), builtColor,
                        LegendText(node.Name, "PRV_LegendEnvelopeUpperTolerance"));
                }

                if (built.LowerY is { Length: > 0 } lowY && built.LowerX is { Length: > 0 } lowX)
                {
                    AddCurve(data, $"{key}envlowtol", lowX, Offset(lowY, -tolerance), builtColor,
                        LegendText(node.Name, "PRV_LegendEnvelopeLowerTolerance"));
                }
            }
        }

        /// <summary>输出节点：判定标点（带结果/等级标签）+ X（或 X/Y）判定范围带</summary>
        private void AppendOutputFocus(PreviewChartData data, PreviewNodeViewModel node)
        {
            if (_lastResult is { } result)
            {
                foreach (TestItemResult item in result.ItemResults)
                {
                    if (!string.Equals(item.NodeId, node.Id, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    AddItemMarker(data, item, ItemMarkerLabel(item), "focus:");
                }
            }

            string key = FocusKey(node.Id);
            GraphNode definition = node.Node.Node;
            if (definition.JudgeAxis is JudgeAxis.X or JudgeAxis.XAndY)
            {
                AppendRangeOverlay(data, $"{key}judgeX", definition.JudgeRange, false,
                    JudgeOverlayColor, LegendText(node.Name, "PRV_JudgeRangeX"));
            }

            if (definition.JudgeAxis is JudgeAxis.Y)
            {
                AppendRangeOverlay(data, $"{key}judgeY", definition.JudgeRange, true,
                    JudgeOverlayColor, LegendText(node.Name, "PRV_JudgeRangeY"));
            }
            else if (definition.JudgeAxis == JudgeAxis.XAndY)
            {
                AppendRangeOverlay(data, $"{key}judgeY", definition.JudgeRangeY, true,
                    JudgeOverlayColor, LegendText(node.Name, "PRV_JudgeRangeY"));
            }
        }

        /// <summary>数据持久化：画其直连上游节点产出的曲线（自身不产出数据）</summary>
        private void AppendPersistenceFocus(PreviewChartData data, PreviewNodeViewModel node)
        {
            foreach (PreviewConnectionViewModel connection in Connections)
            {
                if (!string.Equals(connection.ToNodeId, node.Id, StringComparison.Ordinal))
                {
                    continue;
                }

                if (TryFindNodeOutput(connection.FromNodeId) is not { Curve: { Count: > 0 } curve })
                {
                    continue;
                }

                PreviewNodeViewModel? upstream = Nodes.FirstOrDefault(item =>
                    string.Equals(item.Id, connection.FromNodeId, StringComparison.Ordinal));
                data.Curves.Add(new PreviewCurveLine(
                    $"{FocusKey(node.Id)}up:{connection.FromNodeId}", curve.X, curve.Y,
                    NodeColor(connection.FromNodeId), upstream?.Name ?? connection.FromNodeId, false));
            }
        }

        /// <summary>测试项标点（隐藏项不画；颜色空则按判定 OK 绿/NG 红）</summary>
        /// <param name="keyPrefix">key 前缀（聚焦态传 <c>focus:</c>，与整链视图的标点区分）</param>
        private static void AddItemMarker(
            PreviewChartData data, TestItemResult item, string label, string keyPrefix = "")
        {
            if (item.Marker is not { } marker || !item.MarkerVisible || item.IsHidden)
            {
                return;
            }

            string markerColor = PreviewTestItemState.MarkerColor(item);
            string labelColor = string.IsNullOrWhiteSpace(item.MarkerLabelColor) ? markerColor : item.MarkerLabelColor!;
            AddDedupMarker(data, $"{keyPrefix}item:{item.NodeId}:{item.ItemName}", marker.X, marker.Y, label,
                markerColor, labelColor, item.MarkerShowLabel);
        }

        /// <summary>
        /// 节点输出点集（找点类算法的结果）：此前完全没画，聚焦到这类节点时图上是一片空白。
        /// 单点直接用节点名，多点追加序号。
        /// </summary>
        private static void AppendNodePoints(
            PreviewChartData data, string keyPrefix, string nodeName, string color, NodeOutput output)
        {
            if (output.Points is not { Count: > 0 } points)
            {
                return;
            }

            bool numbered = points.Count > 1;
            for (int i = 0; i < points.Count; i++)
            {
                CurvePoint point = points[i];
                AddDedupMarker(
                    data, numbered ? $"{keyPrefix}:{i}" : keyPrefix, point.X, point.Y,
                    numbered ? $"{nodeName} #{i + 1}" : nodeName, color);
            }
        }

        /// <summary>标点重合容差：同一坐标（1e-6 内）只画一个点，标签合并展示</summary>
        private const double MarkerMergeTolerance = 1e-6;

        /// <summary>
        /// 标点统一入口：与已有点坐标重合时只把标签拼上去，避免同一点叠画多个标记互相遮挡
        /// （典型场景：曲线节点 + 区间统计的最大值点 + 下游测试项输出点落在同一坐标）。
        /// </summary>
        private static void AddDedupMarker(
            PreviewChartData data, string key, double x, double y, string label,
            string color, string? labelColor = null, bool showLabel = true)
        {
            for (int i = 0; i < data.Markers.Count; i++)
            {
                PreviewMarkerPoint exist = data.Markers[i];
                if (Math.Abs(exist.X - x) <= MarkerMergeTolerance
                    && Math.Abs(exist.Y - y) <= MarkerMergeTolerance)
                {
                    data.Markers[i] = exist with { Label = $"{exist.Label} / {label}" };
                    return;
                }
            }

            data.Markers.Add(new PreviewMarkerPoint(
                key, x, y, label, color, labelColor ?? color, showLabel, true));
        }

        /// <summary>标点标签：判定结果 + 等级（聚焦时单独看一个节点，标签要能自证结论）</summary>
        private static string ItemMarkerLabel(TestItemResult item)
        {
            string state = PreviewTestItemState.StateText(item);
            return item.Level is { Length: > 0 } level
                ? $"{item.ItemName} {state} · {level}"
                : $"{item.ItemName} {state}";
        }

        /// <summary>把一条范围串按轴向画成区间带 + 两条边界线（带体加深、线保原色，两类范围靠色相区分）</summary>
        private static void AppendRangeOverlay(
            PreviewChartData data, string key, string? rangeText, bool horizontal, string color, string label)
        {
            if (string.IsNullOrWhiteSpace(rangeText))
            {
                return;
            }

            // 控件对七位色串还会再叠一层软 alpha，直接传原色会把带体洗到几乎不可见：
            // 带体先自行取约 30% alpha（九位串会被控件原样放行），边界虚线仍用原色保证可读
            string bandColor = BandColor(color);
            IReadOnlyList<RangeSegment> segments = RangeCollection.Parse(rangeText).Segments;
            for (int i = 0; i < segments.Count; i++)
            {
                RangeSegment segment = segments[i];
                string suffix = segments.Count > 1 ? $"[{i}]" : string.Empty;
                if (horizontal)
                {
                    data.YSpans.Add(new PreviewYSpan($"{key}:span{suffix}", segment.Low, segment.High, bandColor));
                    data.Lines.Add(new PreviewLineMark($"{key}:low{suffix}", segment.Low, true, color, label, true));
                    data.Lines.Add(new PreviewLineMark($"{key}:high{suffix}", segment.High, true, color, label, true));
                }
                else
                {
                    data.XSpans.Add(new PreviewXSpan($"{key}:span{suffix}", segment.Low, segment.High, bandColor));
                    data.Lines.Add(new PreviewLineMark($"{key}:low{suffix}", segment.Low, false, color, label, true));
                    data.Lines.Add(new PreviewLineMark($"{key}:high{suffix}", segment.High, false, color, label, true));
                }
            }
        }

        /// <summary>给六位十六进制色串补约 30% alpha（已是带 alpha 的长串则原样返回）</summary>
        private static string BandColor(string hex) => hex.Length == 7 ? hex + "4D" : hex;

        /// <summary>聚焦视图范围：按内容 X 区间收窄（Y 自适应），无内容时退回整图</summary>
        private static void ApplyFocusedWindow(PreviewChartData data)
        {
            double min = double.MaxValue;
            double max = double.MinValue;
            foreach (PreviewCurveLine line in data.Curves)
            {
                for (int i = 0; i < line.X.Length; i++)
                {
                    min = Math.Min(min, line.X[i]);
                    max = Math.Max(max, line.X[i]);
                }
            }

            foreach (PreviewMarkerPoint marker in data.Markers)
            {
                min = Math.Min(min, marker.X);
                max = Math.Max(max, marker.X);
            }

            if (!(max > min))
            {
                return;
            }

            double padding = (max - min) * 0.05;
            data.FocusXMin = min - padding;
            data.FocusXMax = max + padding;
        }

        /// <summary>图表是否有内容（驱动三态空态提示）</summary>
        private void UpdateChartContentState(PreviewChartData data)
        {
            bool hasContent = data.Curves.Count > 0 || data.Markers.Count > 0;
            if (_hasChartContent == hasContent)
            {
                return;
            }

            _hasChartContent = hasContent;
            this.RaisePropertyChanged(nameof(HasChartContent));
            this.RaisePropertyChanged(nameof(ChartEmptyHint));
        }

        /// <summary>节点曲线配色（按画布节点顺序取稳定 8 色常量）</summary>
        private string NodeColor(string nodeId)
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (string.Equals(Nodes[i].Id, nodeId, StringComparison.Ordinal))
                {
                    return NodePalette[i % NodePalette.Length];
                }
            }

            return NodePalette[0];
        }

        /// <summary>按节点 Id 取输出载荷（未运行/节点失败为 null）</summary>
        private NodeOutput? TryFindNodeOutput(string nodeId)
        {
            if (_lastResult is null)
            {
                return null;
            }

            foreach (NodeExecutionResult node in _lastResult.NodeResults)
            {
                if (string.Equals(node.NodeId, nodeId, StringComparison.Ordinal))
                {
                    return node.Output;
                }
            }

            return null;
        }

        /// <summary>从执行结果里找该曲线输出节点的包络显示载荷</summary>
        private EnvelopeDisplay? TryFindResultEnvelope(string nodeId)
        {
            if (_lastResult is null)
            {
                return null;
            }

            foreach (CurveDisplayRequest request in _lastResult.CurveDisplayRequests)
            {
                if (!string.Equals(request.NodeId, nodeId, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (CurveDisplayEntry entry in request.Entries)
                {
                    if (entry.Envelope is { } envelope)
                    {
                        return envelope;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 参数键对应的区间是否落在 X 轴（决定区间带画成竖向带还是横向带）。
        /// range 的轴向随工具而定：区间统计族的 axis 是「统计轴」，区间落在另一根轴
        /// （axis=Y 即在 X 区间内统计 Y 值 ⇒ X 区间）；其余工具的 range 一律是 X 限定区间。
        /// 见 SectionStatisticsTool / SectionStatisticsEnhancedTool 的参数说明。
        /// </summary>
        private static bool IsRangeOnXAxis(GraphNodeViewModel nodeVm, string key)
        {
            switch (key)
            {
                case "yRange":
                    return false;
                case "xRange":
                case "detectionRange":
                    return true;
                default:
                    ToolParameterItemViewModel? axis =
                        nodeVm.ParameterItems.FirstOrDefault(item => item.Descriptor.Key == "axis");
                    return axis is null || !string.Equals(axis.TextValue, "X", StringComparison.OrdinalIgnoreCase);
            }
        }

        private static void AddCurve(
            PreviewChartData data, string key, double[]? x, double[]? y, string color, string? label)
        {
            if (x is not { Length: > 0 } || y is not { Length: > 0 })
            {
                return;
            }

            data.Curves.Add(new PreviewCurveLine(key, x, y, color, label, true));
        }

        /// <summary>
        /// 聚焦态图表 key 前缀：控件按 key 唯一（同 key 直接替换），多锚点同画时
        /// 必须按节点分命名空间，否则后画的节点会把前一个节点的曲线/包络顶掉。
        /// </summary>
        private static string FocusKey(string nodeId) => $"focus:{nodeId}:";

        /// <summary>图例文案：节点名 · 中文项名（label 传空时控件会把内部 key 当图例，用户看不懂）</summary>
        private static string LegendText(string name, string key) =>
            $"{name} · {LanguageManager.Instance[key]}";

        /// <summary>按 Id 取画布包装节点（整链视图判断曲线显示开关用）</summary>
        private PreviewNodeViewModel? FindPreviewNode(string nodeId)
        {
            foreach (PreviewNodeViewModel node in Nodes)
            {
                if (string.Equals(node.Id, nodeId, StringComparison.Ordinal))
                {
                    return node;
                }
            }

            return null;
        }

        private static double[] Offset(double[] values, double delta)
        {
            double[] shifted = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                shifted[i] = values[i] + delta;
            }

            return shifted;
        }

        private static string ReadText(GraphNode node, string key) =>
            node.Parameters.TryGetValue(key, out object? value) && value is not null
                ? value.ToString() ?? string.Empty
                : string.Empty;

        private static double ReadDouble(GraphNode node, string key) =>
            double.TryParse(ReadText(node, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : 0;

        /// <summary>图表需要重绘</summary>
        private void RaiseChartInvalidated() => ChartInvalidated?.Invoke(this, EventArgs.Empty);

        #endregion

        #region 导出

        /// <summary>选择导出目录（FolderBrowserDialog；取消保持原值）</summary>
        private void ChooseExportFolder()
        {
            try
            {
                System.Windows.Forms.FolderBrowserDialog dialog = new()
                {
                    Description = LanguageManager.Instance["PRV_ExportFolder"],
                    ShowNewFolderButton = true,
                    SelectedPath = Directory.Exists(ExportFolder)
                        ? ExportFolder
                        : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                };
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    ExportFolder = dialog.SelectedPath;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to pick export folder: {ex.Message}", ex, category: LogCategory.UserAction);
                ExportHint = string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_ExportFailed"], ex.Message);
            }
        }

        /// <summary>工位号解析（非法值回落 1）</summary>
        private int StationValue() =>
            int.TryParse(StationNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out int station) && station > 0
                ? station
                : 1;

        /// <summary>
        /// 按真实存盘结构导出当前预览结果：完整复刻模式写 {根}\{档案}\{yyyy}\{MM}\{dd}\{N}#工位\测试结果\{SN}，
        /// 仅 run 目录模式直接写进所选目录；两种模式内容一致（曲线/点/数值/详细/截图/汇总）。
        /// </summary>
        private async Task ExportAsync()
        {
            if (_lastResult is not { } result)
            {
                ExportHint = LanguageManager.Instance["PRV_NoInputCurve"];
                ExportState = SaveButtonState.Failed;
                return;
            }

            if (string.IsNullOrWhiteSpace(ExportFolder))
            {
                ExportHint = LanguageManager.Instance["PRV_ExportFolder"];
                ExportState = SaveButtonState.Failed;
                return;
            }

            DateTime now = DateTime.Now;
            int stationNumber = StationValue();
            string? serial = string.IsNullOrWhiteSpace(SerialNumber) ? null : SerialNumber.Trim();

            PersistencePayload payload = new()
            {
                SavedAt = now,
                OverallOk = result.OverallOk,
                OverallLevel = result.OverallLevel,
                ItemResults = [.. result.ItemResults.Where(item => item.ShouldPersist)],
                Entries = [.. result.PersistenceRequests.SelectMany(request => request.Entries)],
            };

            // 与实时保存同口径：档案「浮点数精度」开启时导出前收敛浮点，
            // 否则 CSV/Xlsx 会出现 0.30000000000000004 这类尾差而现场保存却是 0.3
            if (_archive?.EditingProfile.EffectiveSavedValueDecimalPlaces is { } decimalPlaces)
            {
                payload = SavedValueRounding.Apply(payload, decimalPlaces);
            }

            // 截图必须在 UI 线程抓（ScottPlot 渲染），抓完再进后台写盘
            byte[]? chartPng = ChartImageProvider?.Invoke();
            TestRunFileContext context = new()
            {
                RootPath = ExportFolder,
                ArchiveName = ArchiveName,
                StationNumber = stationNumber,
                SerialNumber = serial,
                RecordTime = now,
                WriteRollingSummaries = false,
            };
            string folder = ExportFolder;
            bool fullStructure = FullStructure;
            ExportState = SaveButtonState.Saving;

            try
            {
                string target = await Task.Run(() => fullStructure
                    ? TestDataFileWriter.WriteRun(context, payload, PersistenceContentKind.All, chartPng, null)
                    : TestDataFileWriter.WriteRunAt(folder, context, payload, PersistenceContentKind.All, chartPng, null));

                _lastExportDirectory = target;
                this.RaisePropertyChanged(nameof(CanOpenExportFolder));
                // 导出完成后收起设置抽屉，回到画布与图表
                IsExportPanelOpen = false;
                ExportHint = string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_ExportSucceeded"], target);
                ExportState = SaveButtonState.Success;
            }
            catch (Exception ex)
            {
                ExportHint = string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_ExportFailed"], ex.Message);
                ExportState = SaveButtonState.Failed;
                AppLogger.Error($"Failed to export graph preview: {ex.Message}", ex, category: LogCategory.Data);
            }
            finally
            {
                // 漏网异常兜底：仍是 Saving 就补置 Failed，按钮不永久转圈
                if (ExportState == SaveButtonState.Saving)
                {
                    ExportState = SaveButtonState.Failed;
                }
            }
        }

        /// <summary>打开上次导出的目录</summary>
        private void OpenExportFolder() => OpenFolder(_lastExportDirectory);

        /// <summary>打开批量导出某条明细的产出目录（结果行内「打开目录」）</summary>
        /// <param name="result">该条执行结果（跳过/失败时目录为空，调用侧已隐藏按钮）</param>
        private void OpenBatchResultFolder(CaseBatchItemResult result) => OpenFolder(result.OutputDirectory);

        /// <summary>
        /// 用资源管理器打开目录。目录被删掉或路径写错时回退到最近一级已存在的祖先，
        /// 避免「点了没反应」；失败只记日志，不打断界面。
        /// </summary>
        /// <param name="path">待打开目录（可以尚未创建）</param>
        private static void OpenFolder(string? path)
        {
            string? existing = GraphBatchExportViewModel.ResolveExistingDirectory(path);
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
                AppLogger.Error($"Failed to open folder: {ex.Message}", ex, category: LogCategory.UserAction);
            }
        }

        #endregion

        /// <summary>关闭窗口时的清理：解绑管线事件、停计时器、取消在跑执行、释放包装对象</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _editor.PipelineChanged -= OnPipelineChanged;
            _editor.PropertyChanged -= OnEditorPropertyChanged;
            // 档案页是单例，预览窗关掉后必须解绑，否则一个常驻 VM 持续挂着已关窗口的订阅
            _archiveDirtySubscription?.Dispose();
            _archiveDirtySubscription = null;
            _archive = null;
            _debounce.Stop();
            _debounce.Tick -= OnDebounceTick;

            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;

            foreach (PreviewNodeViewModel node in Nodes)
            {
                node.Dispose();
            }

            foreach (PreviewConnectionViewModel connection in Connections)
            {
                connection.Dispose();
            }

            ChartImageProvider = null;
            ChartInvalidated = null;
            RequestedNodeEditor = null;
            // 抽屉 VM 自己管理在跑批次：关窗即取消，不让后台线程继续写盘
            BatchExport.Dispose();
        }

        /// <summary>
        /// 模块图像能力汇总（按 <c>is</c> 分派可选能力接口）：图表规格决定图表怎么画，
        /// 面板模板决定老结构整机面板怎么复刻。两者都可缺失，缺失则对应图像不生成。
        /// </summary>
        private CaseRenderSources? BuildRenderSources()
        {
            if (_archive?.EditingModule is not { } module)
            {
                return null;
            }

            return new CaseRenderSources(
                module as ICaseChartSpecProvider,
                module as ILegacyStationPanelTemplateProvider);
        }

        /// <summary>
        /// 当前预览曲线快照（内存源用）：新建字典，不把行 VM 传给后台（避免跨线程读写 UI 状态）。
        /// </summary>
        private IReadOnlyDictionary<string, CurveData> SnapshotInputCurves() =>
            _inputCurves
                .Where(pair => pair.Value.HasCurve)
                .ToDictionary(pair => pair.Key, pair => pair.Value.Curve!, StringComparer.Ordinal);

        /// <summary>
        /// 当前预览的测试信息（内存源用）：序列号/工位/档案取导出设置里的当前值，时间取当下；
        /// 按目录批量时这四项全部改从被导入数据里取（需求4）。
        /// </summary>
        private CaseRecord BuildCurrentCaseRecord()
        {
            DateTime now = DateTime.Now;
            string serial = string.IsNullOrWhiteSpace(SerialNumber)
                ? now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
                : SerialNumber.Trim();
            return new CaseRecord(ExportFolder, serial, now, StationValue(), ArchiveName, false);
        }
    }
}
