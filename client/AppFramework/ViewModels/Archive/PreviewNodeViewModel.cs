using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using ReactiveUI;
using ReactiveUI.Primitives;
// 别名：WinForms 隐式 using 也引入 System.Drawing，画刷必须显式定向到 WPF 媒体类型
using Brush = System.Windows.Media.Brush;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 预览页节点的运行态（卡片标题条右侧扩展胶囊的唯一来源）。
    /// <c>None</c> = 未运行（不显示胶囊）；<c>Ok/Ng</c> = 输出节点的判定汇总；<c>Failed</c> = 节点计算失败。
    /// </summary>
    public enum PreviewNodeRunState
    {
        None,
        Ok,
        Ng,
        Failed
    }

    /// <summary>
    /// 测试预览页的画布节点：包装 <see cref="GraphNodeViewModel"/>（同一份图副本，不复制参数）。
    /// </summary>
    /// <remarks>
    /// 与编辑页的节点共用卡片外壳（<see cref="IGraphCanvasNode"/>），但运行态、选中态、聚焦态全部自有：
    /// 预览窗非模态，与编辑页并存，任何写回节点的状态都会串到编辑页画布上。
    /// 坐标/名称/状态只读转发，并把节点的变更翻成自身的 PropertyChanged —— 编辑页拖动节点时预览画布跟随。
    /// 快捷参数（判定范围）与曲线导入仍写回节点 VM → <c>NotifyDirty</c> → <c>PipelineChanged</c>，预览页据此自动重跑。
    /// </remarks>
    public sealed class PreviewNodeViewModel : ViewModelBase, IGraphCanvasNode, IDisposable
    {
        /// <summary>曲线输出节点的包络参数键（悬浮卡单列一组只读摘要；范围类与开关类不走这里）</summary>
        private static readonly string[] EnvelopeKeys =
            ["judgeMode", "envelopeColor", "tolerance"];

        /// <summary>取值范围类参数键（处理类与曲线输出节点悬浮卡的快速编辑行；与图表区间带同口径）</summary>
        private static readonly string[] RangeParameterKeys = ["range", "xRange", "yRange", "detectionRange"];

        /// <summary>曲线输出参数键：是否在图表显示包络（工具参数 showEnvelope）</summary>
        private const string ShowEnvelopeParameterKey = "showEnvelope";

        /// <summary>曲线输出参数键：是否显示到界面（悬浮卡用独立开关行渲染，不进参数摘要）</summary>
        private const string ShowOnChartParameterKey = "showOnChart";

        private readonly GraphNodeViewModel _node;
        private readonly Action<PreviewNodeViewModel>? _openEditor;
        private readonly Action<PreviewNodeViewModel>? _toggleFocus;

        private PreviewInputCurveViewModel? _inputCurve;
        private PreviewNodeRunState _runState;
        private bool _isSharedCurve;
        private string _resultText = string.Empty;
        private string _judgeValueText = string.Empty;
        private string _levelText = PreviewTestItemState.EmptyText;
        private Brush _resultBrush = PreviewTestItemState.ThemeBrush("SecondaryTextBrush");
        private Brush _resultBackgroundBrush = PreviewTestItemState.ThemeBrush("SplitBrush");
        private bool _isSelected;
        private bool _isFocusAnchor;
        private bool _isFocusDimmed;
        private bool _isDragging;
        private bool _isEditorOpen;
        private bool _isWindowActive = true;

        /// <summary>
        /// 包装一个画布节点。
        /// </summary>
        /// <param name="node">画布节点 VM（图副本内的实例）</param>
        /// <param name="openEditor">打开节点编辑大窗的回调（悬浮卡里的「打开节点编辑」按钮；可为 null）</param>
        /// <param name="toggleFocus">加入/移出聚焦集合的回调（悬浮卡里的聚焦按钮；可为 null）</param>
        public PreviewNodeViewModel(
            GraphNodeViewModel node,
            Action<PreviewNodeViewModel>? openEditor = null,
            Action<PreviewNodeViewModel>? toggleFocus = null)
        {
            _node = node ?? throw new ArgumentNullException(nameof(node));
            _openEditor = openEditor;
            _toggleFocus = toggleFocus;
            OpenEditorCommand = ReactiveCommand.Create(() => _openEditor?.Invoke(this));
            ToggleFocusCommand = ReactiveCommand.Create(() => _toggleFocus?.Invoke(this));
            _node.PropertyChanged += OnNodePropertyChanged;
            _node.ParameterItems.CollectionChanged += OnParameterItemsChanged;
        }

        #region 画布契约（只读转发）

        /// <summary>节点 Id（连线端点、结果映射、选中恢复都用它）</summary>
        public string Id => _node.Id;

        /// <summary>节点分区（决定标题条配色与端口）</summary>
        public NodeKind Kind => _node.Kind;

        /// <summary>节点名称</summary>
        public string Name => _node.Name;

        /// <summary>副标题（工具名/数据源键等，由节点 VM 统一口径）</summary>
        public string SubtitleText => _node.SubtitleText;

        /// <summary>分区显示名</summary>
        public string KindDisplayText => _node.KindDisplayText;

        /// <summary>是否显示「工具名」（悬浮卡头部「分类 · 工具名」与编辑页同口径）</summary>
        public bool HasToolSlot => _node.HasToolSlot;

        /// <summary>工具显示名（悬浮卡头部右侧）</summary>
        public string ToolDisplayName => _node.ToolDisplayName;

        /// <summary>输出项排序号文本</summary>
        public string SortNumberText => _node.SortNumberText;

        /// <summary>状态灯四态（校验/禁用/隐藏口径沿用节点自身，预览页不另立一套）</summary>
        public GraphNodeStatus Status => _node.Status;

        /// <summary>是否启用</summary>
        public bool Enabled => _node.Enabled;

        /// <summary>
        /// 是否「禁用即透传」的加工节点（禁用的滤波/校正）：引擎不执行工具，只把上游载荷原样转发。
        /// <para>
        /// 预览图不为它画曲线：它的「输出」就是上游那份数据，再画一条只是与上游完全重合的重复线，
        /// 现场读起来反而像「禁用了滤波却还在出滤波结果」。口径唯一来源
        /// <see cref="GraphEffectiveView.IsPassThrough"/>，与引擎/校验器/连线观感保持一致。
        /// </para>
        /// </summary>
        public bool IsPassThrough => GraphEffectiveView.IsPassThrough(_node.Node);

        /// <summary>是否输出节点（测试项）</summary>
        public bool IsOutput => _node.IsOutput;

        /// <summary>是否数据源节点（导入曲线的挂载点）</summary>
        public bool IsSource => _node.IsSource;

        /// <summary>是否数据持久化节点（导出分组的来源）</summary>
        public bool IsPersistence => _node.IsPersistence;

        /// <summary>是否曲线输出节点（悬浮卡给「显示到图表」与包络参数）</summary>
        public bool IsCurveDisplay => _node.IsCurveDisplayNode;

        /// <summary>是否有图校验错误</summary>
        public bool IsInvalid => _node.IsInvalid;

        /// <summary>校正是否过期</summary>
        public bool IsCorrectionExpired => _node.IsCorrectionExpired;

        /// <summary>是否显示「已隐藏」徽章</summary>
        public bool ShowHiddenBadge => _node.ShowHiddenBadge;

        /// <summary>是否有左输入端口</summary>
        public bool HasInputPort => _node.HasInputPort;

        /// <summary>是否有右输出端口</summary>
        public bool HasOutputPort => _node.HasOutputPort;

        /// <summary>画布逻辑坐标 X（转发编辑页布局）</summary>
        public double EditorX => _node.EditorX;

        /// <summary>画布逻辑坐标 Y（转发编辑页布局）</summary>
        public double EditorY => _node.EditorY;

        /// <summary>画布点选写回（本页据此聚焦，不写回节点）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => this.RaiseAndSetIfChanged(ref _isSelected, value);
        }

        /// <summary>聚焦锚点（主色描边；由预览 VM 按聚焦集合置位）</summary>
        public bool IsFocusAnchor => _isFocusAnchor;

        /// <summary>悬浮卡聚焦按钮文案：已在聚焦集合里则为「移出聚焦」，否则为「加入聚焦」</summary>
        public string FocusActionText => _isFocusAnchor
            ? LanguageManager.Instance["PRV_FocusRemoveNode"]
            : LanguageManager.Instance["PRV_FocusAddNode"];

        /// <summary>聚焦淡化态（链路外降不透明度；自有字段，不写回节点）</summary>
        public bool IsFocusDimmed
        {
            get => _isFocusDimmed;
            set => this.RaiseAndSetIfChanged(ref _isFocusDimmed, value);
        }

        /// <summary>拖动中（预览页布局只读，恒为 false；契约需要）</summary>
        public bool IsDragging
        {
            get => _isDragging;
            set => this.RaiseAndSetIfChanged(ref _isDragging, value);
        }

        /// <summary>节点编辑大窗是否开着（开着时悬浮卡隐退）</summary>
        public bool IsEditorOpen => _isEditorOpen;

        /// <summary>预览宿主窗是否前台激活（失活时悬浮卡隐退，避免独立 HWND 遮挡其它应用）</summary>
        public bool IsWindowActive => _isWindowActive;

        /// <summary>原始节点 VM（打开节点编辑大窗、取工具参数等需要）</summary>
        public GraphNodeViewModel Node => _node;

        #endregion

        #region 运行态（卡片扩展胶囊）

        /// <summary>运行态（None = 未运行，不显示胶囊）</summary>
        public PreviewNodeRunState RunState
        {
            get => _runState;
            private set
            {
                this.RaiseAndSetIfChanged(ref _runState, value);
                this.RaisePropertyChanged(nameof(HasResult));
            }
        }

        /// <summary>是否有结果胶囊（未运行时不占标题条位置）</summary>
        public bool HasResult => _runState != PreviewNodeRunState.None;

        /// <summary>结果胶囊文字（OK / NG / 失败）</summary>
        public string ResultText
        {
            get => _resultText;
            private set => this.RaiseAndSetIfChanged(ref _resultText, value);
        }

        /// <summary>结果胶囊文字色（有底色时走反色，失败走反色）</summary>
        public Brush ResultBrush
        {
            get => _resultBrush;
            private set => this.RaiseAndSetIfChanged(ref _resultBrush, value);
        }

        /// <summary>结果胶囊底色（OK 绿 / NG 红 / 失败红）</summary>
        public Brush ResultBackgroundBrush
        {
            get => _resultBackgroundBrush;
            private set => this.RaiseAndSetIfChanged(ref _resultBackgroundBrush, value);
        }

        /// <summary>等级文本（输出节点命中分级；未命中为 "-"）</summary>
        public string LevelText
        {
            get => _levelText;
            private set
            {
                this.RaiseAndSetIfChanged(ref _levelText, value);
                this.RaisePropertyChanged(nameof(HasLevel));
            }
        }

        /// <summary>是否有等级（有才显示等级色块）</summary>
        public bool HasLevel => _levelText != PreviewTestItemState.EmptyText;

        /// <summary>判定值文本（输出节点的补偿后判定值；悬浮卡展示）</summary>
        public string JudgeValueText
        {
            get => _judgeValueText;
            private set => this.RaiseAndSetIfChanged(ref _judgeValueText, value);
        }

        /// <summary>
        /// 落地一次执行的运行态：
        /// 节点计算失败 → Failed；输出节点按所属测试项汇总（任一 NG 即 NG）；中间节点跑通不留标记。
        /// </summary>
        /// <param name="result">本节点的执行结果（未执行传 null）</param>
        /// <param name="items">本节点产出的测试项结果（非输出节点为空）</param>
        internal void ApplyRun(NodeExecutionResult? result, IReadOnlyList<TestItemResult>? items)
        {
            if (result is { IsSuccess: false })
            {
                RunState = PreviewNodeRunState.Failed;
                ResultText = LanguageManager.Instance["PRV_NodeRunFailed"];
                ResultBrush = PreviewTestItemState.ThemeBrush("ReverseTextBrush");
                ResultBackgroundBrush = PreviewTestItemState.ThemeBrush("DangerBrush");
                LevelText = PreviewTestItemState.EmptyText;
                JudgeValueText = result.Error ?? string.Empty;
                return;
            }

            if (items is not { Count: > 0 })
            {
                ResetRun();
                return;
            }

            bool ng = items.Any(item => item.IsJudged && !item.IsOk);
            RunState = ng ? PreviewNodeRunState.Ng : PreviewNodeRunState.Ok;
            ResultText = ng ? "NG" : "OK";
            ResultBrush = PreviewTestItemState.ThemeBrush("ReverseTextBrush");
            ResultBackgroundBrush = PreviewTestItemState.ThemeBrush(ng ? "DangerBrush" : "SuccessBrush");
            LevelText = items
                .Select(PreviewTestItemState.LevelText)
                .FirstOrDefault(text => text != PreviewTestItemState.EmptyText) ?? PreviewTestItemState.EmptyText;
            JudgeValueText = string.Join(" / ", items.Select(PreviewTestItemState.ValueText));

            // 中间节点跑通不必在卡上留标记：胶囊只回答「这一项判得怎么样」
            if (!IsOutput && RunState == PreviewNodeRunState.Ok)
            {
                RunState = PreviewNodeRunState.None;
            }
        }

        /// <summary>回到未运行态（重新运行前 / 无输入曲线时调用）</summary>
        internal void ResetRun()
        {
            RunState = PreviewNodeRunState.None;
            ResultText = string.Empty;
            ResultBrush = PreviewTestItemState.ThemeBrush("SecondaryTextBrush");
            ResultBackgroundBrush = PreviewTestItemState.ThemeBrush("SplitBrush");
            LevelText = PreviewTestItemState.EmptyText;
            JudgeValueText = string.Empty;
        }

        #endregion

        #region 数据源节点：导入曲线

        /// <summary>本节点挂载的导入曲线行（按 InputKey 从预览 VM 的缓存取；无匹配键为 null）</summary>
        public PreviewInputCurveViewModel? InputCurve
        {
            get => _inputCurve;
            private set
            {
                if (ReferenceEquals(_inputCurve, value))
                {
                    return;
                }

                if (_inputCurve is not null)
                {
                    _inputCurve.PropertyChanged -= OnInputCurvePropertyChanged;
                }

                _inputCurve = value;

                if (_inputCurve is not null)
                {
                    _inputCurve.PropertyChanged += OnInputCurvePropertyChanged;
                }

                this.RaisePropertyChanged();
                RaiseInputCurveState();
            }
        }

        /// <summary>是否可导入（有匹配的数据源键）</summary>
        public bool CanImport => _inputCurve is not null;

        /// <summary>是否已导入有效曲线</summary>
        public bool HasCurve => _inputCurve?.HasCurve == true;

        /// <summary>导入态文字（文件名与点数；未导入给提示）</summary>
        public string ImportStatusText
        {
            get
            {
                if (_inputCurve is null)
                {
                    return LanguageManager.Instance["PRV_NodeCurveMissing"];
                }

                return _inputCurve.HasCurve
                    ? string.Format(CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_NodeCurveLoadedFormat"],
                        _inputCurve.FileName,
                        _inputCurve.Curve!.Count.ToString(CultureInfo.CurrentCulture))
                    : LanguageManager.Instance["PRV_NodeCurveMissing"];
            }
        }

        /// <summary>导入失败原因（空串=无错误）</summary>
        public string ImportErrorText => _inputCurve?.ErrorText ?? string.Empty;

        /// <summary>有导入错误</summary>
        public bool HasImportError => _inputCurve?.HasError == true;

        /// <summary>曲线是否显示在图表（只影响显示，隐藏后仍参与执行）</summary>
        public bool IsCurveVisible
        {
            get => _inputCurve?.IsVisible ?? false;
            set
            {
                if (_inputCurve is { } curve && curve.IsVisible != value)
                {
                    curve.IsVisible = value;
                    this.RaisePropertyChanged();
                }
            }
        }

        /// <summary>导入曲线（无匹配数据源键时为 null，界面据此隐藏按钮）</summary>
        public ReactiveCommand<RxVoid, RxVoid>? ImportCommand => _inputCurve?.ImportCommand;

        /// <summary>清除已导入曲线</summary>
        public ReactiveCommand<RxVoid, RxVoid>? ClearImportCommand => _inputCurve?.ClearCommand;

        /// <summary>挂载导入曲线行（由预览 VM 在节点集合重建时按 InputKey 取实例）</summary>
        internal void SetInputCurve(PreviewInputCurveViewModel? curve) => InputCurve = curve;

        /// <summary>
        /// 同键多源节点共享同一份导入曲线（悬浮卡提示用）：
        /// 导入仍落在同一个实例上，提示是为了避免用户以为「换个节点导入就把上一个冲掉了」。
        /// </summary>
        public bool IsSharedCurve
        {
            get => _isSharedCurve;
            private set => this.RaiseAndSetIfChanged(ref _isSharedCurve, value);
        }

        /// <summary>标记本节点的数据源键是否被多个节点共用</summary>
        internal void SetSharedCurve(bool shared)
        {
            if (_isSharedCurve != shared)
            {
                IsSharedCurve = shared;
            }
        }

        #endregion

        #region 输出节点：判定范围快捷编辑

        /// <summary>是否显示判定范围行（只有输出节点有判定范围）</summary>
        public bool ShowJudgeRange => _node.IsOutput;

        /// <summary>是否 XAndY 组合判定（显示 Y 判定范围行）</summary>
        public bool ShowJudgeRangeY => _node.IsXyCombined;

        /// <summary>判定范围（判定轴 X 或 Y；空串=不判定）</summary>
        public string JudgeRangeText
        {
            get => _node.JudgeRangeText;
            set => _node.JudgeRangeText = value;
        }

        /// <summary>Y 判定范围（仅 XAndY 组合判定时生效）</summary>
        public string JudgeRangeYText
        {
            get => _node.JudgeRangeYText;
            set => _node.JudgeRangeYText = value;
        }

        /// <summary>判定范围格式错误（空串=无错误）</summary>
        public string JudgeRangeError => _node.JudgeRangeError;

        /// <summary>Y 判定范围格式错误</summary>
        public string JudgeRangeYError => _node.JudgeRangeYError;

        /// <summary>判定范围只读摘要（悬浮卡头部一眼看清按什么范围判）</summary>
        public string JudgeRangeSummaryText => PreviewTestItemState.JudgeRangeSummary(
            _node.JudgeRangeText, ShowJudgeRangeY ? _node.JudgeRangeYText : null);

        /// <summary>判定范围行标签（XAndY 组合判定时区分两根轴；单轴就是「判定范围」）</summary>
        public string JudgeRangeLabelText => _node.IsXyCombined
            ? LanguageManager.Instance["PRV_JudgeRangeX"]
            : LanguageManager.Instance["PRV_JudgeRange"];

        /// <summary>Y 判定范围行标签</summary>
        public string JudgeRangeYLabelText => LanguageManager.Instance["PRV_JudgeRangeY"];

        /// <summary>判定范围合法段摘要（输入框下方 chips，与编辑页同一套解析口径）</summary>
        public IReadOnlyList<string> JudgeRangeSegments => _node.JudgeRangeSegments;

        /// <summary>存在可展示的判定范围段摘要</summary>
        public bool HasJudgeRangeSegments => _node.HasJudgeRangeSummary;

        /// <summary>Y 判定范围合法段摘要</summary>
        public IReadOnlyList<string> JudgeRangeYSegments => _node.JudgeRangeYSegments;

        /// <summary>存在可展示的 Y 判定范围段摘要</summary>
        public bool HasJudgeRangeYSegments => _node.HasJudgeRangeYSummary;

        /// <summary>打开判定范围可视化编辑器</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenJudgeRangeEditorCommand => _node.OpenJudgeRangeEditorCommand;

        /// <summary>打开 Y 判定范围可视化编辑器</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenJudgeRangeYEditorCommand => _node.OpenJudgeRangeYEditorCommand;

        #endregion

        #region 曲线输出节点：显示开关与包络参数

        /// <summary>曲线输出是否显示到图表（写回 showOnChart 参数项）</summary>
        public bool ShowOnChart
        {
            get => _node.CurveOutputShowOnChart;
            set
            {
                if (_node.CurveOutputShowOnChart == value)
                {
                    return;
                }

                _node.CurveOutputShowOnChart = value;
                this.RaisePropertyChanged();
                this.RaisePropertyChanged(nameof(ShowOnChartStateText));
            }
        }

        /// <summary>曲线是否在图表显示包络（写回 showEnvelope 参数项；关闭后只画曲线不画包络）</summary>
        public bool ShowEnvelope
        {
            get => _node.CurveOutputShowEnvelope;
            set
            {
                if (_node.CurveOutputShowEnvelope == value)
                {
                    return;
                }

                // 写回参数项：节点会在 NotifyParametersChanged 里重通知本属性；这里再显式通知一次，
                // 兜住参数项缺失（写入无效）时开关回弹到真实值的情形
                _node.CurveOutputShowEnvelope = value;
                this.RaisePropertyChanged();
                this.RaisePropertyChanged(nameof(ShowEnvelopeStateText));
            }
        }

        /// <summary>包络参数行（曲线输出节点；只读摘要，可写项已在范围/开关行里）</summary>
        public IReadOnlyList<ToolParameterItemViewModel> EnvelopeParameters =>
            [.. _node.ParameterItems.Where(item =>
                item.IsVisible && EnvelopeKeys.Contains(item.Descriptor.Key, StringComparer.Ordinal))];

        /// <summary>是否有包络参数行</summary>
        public bool HasEnvelopeParameters => EnvelopeParameters.Count > 0;

        #endregion

        #region 处理类节点：取值范围快速编辑

        /// <summary>
        /// 可快速编辑的范围参数（输入适配器/算法/校正/曲线输出等）：
        /// 输出节点的判定范围走独立一组，其余（含曲线输出的 detectionRange）都走统一的范围行模板。
        /// </summary>
        public IReadOnlyList<ToolParameterItemViewModel> RangeParameters =>
            [.. _node.ParameterItems.Where(item =>
                item.IsVisible
                && item.IsRangeParam
                && RangeParameterKeys.Contains(item.Descriptor.Key, StringComparer.Ordinal)
                && !IsOutput)];

        /// <summary>是否有可快速编辑的范围参数</summary>
        public bool HasRangeParameters => RangeParameters.Count > 0;

        /// <summary>
        /// 悬浮卡是否显示「范围参数」组（处理类节点用）：
        /// 曲线输出节点的同批范围行已并入它自己的输出组（两个开关下方），
        /// 不排掉会在同一张卡里出现两遍一模一样的行。
        /// </summary>
        public bool ShowRangeParameters => HasRangeParameters && !IsCurveDisplay;

        #endregion

        #region 悬浮卡：参数摘要

        /// <summary>
        /// 悬浮卡通用参数摘要：可见且未被快捷编辑组（范围行 / 两个输出开关 / 包络摘要）接管的参数项。
        /// 编辑页悬浮卡靠这一块回答「这个节点按什么参数算」，不补就是坐标取值这类纯参数节点整卡没有正文。
        /// </summary>
        public IReadOnlyList<ToolParameterItemViewModel> SummaryParameters =>
            [.. _node.ParameterItems.Where(item => item.IsVisible && !IsQuickEditParameter(item))];

        /// <summary>有可展示的参数摘要行</summary>
        public bool HasSummaryParameters => SummaryParameters.Count > 0;

        /// <summary>
        /// 整卡没有任何可展示参数（给「无参数」提示）：
        /// 数据源节点走导入态、输出节点的判定范围走独立行、未登记工具的参数目录不在本卡展开，都不提示。
        /// </summary>
        public bool ShowNoParameterHint =>
            !IsSource && !IsOutput && !_node.IsUnregisteredTool
            && !HasSummaryParameters && !HasRangeParameters && !HasEnvelopeParameters;

        /// <summary>该参数项是否已由悬浮卡的专用行渲染（避免同一参数在一张卡里出现两遍）</summary>
        private bool IsQuickEditParameter(ToolParameterItemViewModel item)
        {
            string key = item.Descriptor.Key;
            if (item.IsRangeParam && !IsOutput && RangeParameterKeys.Contains(key, StringComparer.Ordinal))
            {
                return true;   // 由 PreviewRangeRowTemplate 渲染（处理类与曲线输出共用同一组）
            }

            return IsCurveDisplay
                && (key is ShowEnvelopeParameterKey or ShowOnChartParameterKey
                    || EnvelopeKeys.Contains(key, StringComparer.Ordinal));
        }

        #endregion

        #region 悬浮卡：未固定态文案

        /// <summary>节点是否已停用（未固定时给一行文字；卡片本身另有灰灯与整体弱化）</summary>
        public bool IsDisabled => _node.IsDisabled;

        /// <summary>本节点的校验错误摘要（悬浮卡异常行；未固定时也要能看出错在哪）</summary>
        public string ValidationErrorSummaryText => _node.ValidationErrorSummaryText;

        /// <summary>是否配置了分级规则</summary>
        public bool HasLevels => _node.HasLevels;

        /// <summary>分级规则条数摘要（「分级规则: N」；分级明细在节点编辑页）</summary>
        public string LevelSummaryText => _node.LevelSummaryText;

        /// <summary>「显示到界面」未固定态文字（开关只在固定后出现，悬浮预览用文字报状态）</summary>
        public string ShowOnChartStateText => SwitchStateText(_node.CurveOutputShowOnChart);

        /// <summary>「显示包络」未固定态文字</summary>
        public string ShowEnvelopeStateText => SwitchStateText(_node.CurveOutputShowEnvelope);

        /// <summary>数据源节点：导入曲线是否画在图上（未固定态文字；无曲线时界面不显示）</summary>
        public string IsCurveVisibleStateText => string.Format(
            CultureInfo.CurrentCulture,
            LanguageManager.Instance["PRV_ChartVisibleFormat"],
            SwitchStateText(IsCurveVisible));

        /// <summary>开关的开/关文案（悬浮卡与数据源可见性共用一份）</summary>
        private static string SwitchStateText(bool value) =>
            LanguageManager.Instance[value ? "PRV_StateOn" : "PRV_StateOff"];

        #endregion

        /// <summary>打开本节点的编辑大窗（悬浮卡按钮）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenEditorCommand { get; }

        /// <summary>加入/移出聚焦集合（悬浮卡按钮；预览 VM 注入回调）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleFocusCommand { get; }

        /// <summary>预览宿主窗激活态写回（窗口 Activated/Deactivated 时统一刷新全部节点）</summary>
        internal void SetWindowActive(bool value)
        {
            if (_isWindowActive != value)
            {
                _isWindowActive = value;
                this.RaisePropertyChanged(nameof(IsWindowActive));
            }
        }

        /// <summary>节点编辑大窗开关写回（开着时悬浮卡隐退，避免与大窗内容重复）</summary>
        internal void SetEditorOpen(bool value)
        {
            if (_isEditorOpen != value)
            {
                _isEditorOpen = value;
                this.RaisePropertyChanged(nameof(IsEditorOpen));
            }
        }

        /// <summary>聚焦锚点写回（预览 VM 按聚焦集合置位，与选中态视觉分层）</summary>
        internal void SetFocusAnchor(bool value)
        {
            if (_isFocusAnchor != value)
            {
                _isFocusAnchor = value;
                this.RaisePropertyChanged(nameof(IsFocusAnchor));
                this.RaisePropertyChanged(nameof(FocusActionText));
            }
        }

        /// <summary>节点属性变化 → 翻成本节点的 PropertyChanged（只翻画布与悬浮卡读的那些）</summary>
        private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(GraphNodeViewModel.Name):
                    this.RaisePropertyChanged(nameof(Name));
                    break;
                case nameof(GraphNodeViewModel.SubtitleText):
                    this.RaisePropertyChanged(nameof(SubtitleText));
                    break;
                case nameof(GraphNodeViewModel.KindDisplayText):
                    this.RaisePropertyChanged(nameof(KindDisplayText));
                    break;
                case nameof(GraphNodeViewModel.ToolDisplayName):
                    this.RaisePropertyChanged(nameof(ToolDisplayName));
                    break;
                case nameof(GraphNodeViewModel.SortNumber):
                case nameof(GraphNodeViewModel.SortNumberText):
                    this.RaisePropertyChanged(nameof(SortNumberText));
                    break;
                case nameof(GraphNodeViewModel.Status):
                    this.RaisePropertyChanged(nameof(Status));
                    break;
                case nameof(GraphNodeViewModel.Enabled):
                case nameof(GraphNodeViewModel.IsDisabled):
                    this.RaisePropertyChanged(nameof(Enabled));
                    this.RaisePropertyChanged(nameof(IsDisabled));
                    break;
                case nameof(GraphNodeViewModel.EditorX):
                    this.RaisePropertyChanged(nameof(EditorX));
                    break;
                case nameof(GraphNodeViewModel.EditorY):
                    this.RaisePropertyChanged(nameof(EditorY));
                    break;
                case nameof(GraphNodeViewModel.IsInvalid):
                    this.RaisePropertyChanged(nameof(IsInvalid));
                    break;
                case nameof(GraphNodeViewModel.ValidationErrorSummaryText):
                    // 异常行在未固定时就要能读出原因，不能只靠状态灯变色
                    this.RaisePropertyChanged(nameof(ValidationErrorSummaryText));
                    break;
                case nameof(GraphNodeViewModel.HasLevels):
                    this.RaisePropertyChanged(nameof(HasLevels));
                    break;
                case nameof(GraphNodeViewModel.LevelSummaryText):
                    // 分级规则增删（节点编辑页）后重算条数摘要
                    this.RaisePropertyChanged(nameof(LevelSummaryText));
                    this.RaisePropertyChanged(nameof(HasLevels));
                    break;
                case nameof(GraphNodeViewModel.IsCorrectionExpired):
                    this.RaisePropertyChanged(nameof(IsCorrectionExpired));
                    break;
                case nameof(GraphNodeViewModel.ShowHiddenBadge):
                    this.RaisePropertyChanged(nameof(ShowHiddenBadge));
                    break;
                case nameof(GraphNodeViewModel.JudgeRangeText):
                    this.RaisePropertyChanged(nameof(JudgeRangeText));
                    this.RaisePropertyChanged(nameof(JudgeRangeError));
                    this.RaisePropertyChanged(nameof(JudgeRangeSummaryText));
                    this.RaisePropertyChanged(nameof(JudgeRangeSegments));
                    this.RaisePropertyChanged(nameof(HasJudgeRangeSegments));
                    break;
                case nameof(GraphNodeViewModel.JudgeRangeYText):
                    this.RaisePropertyChanged(nameof(JudgeRangeYText));
                    this.RaisePropertyChanged(nameof(JudgeRangeYError));
                    this.RaisePropertyChanged(nameof(JudgeRangeSummaryText));
                    this.RaisePropertyChanged(nameof(JudgeRangeYSegments));
                    this.RaisePropertyChanged(nameof(HasJudgeRangeYSegments));
                    break;
                case nameof(GraphNodeViewModel.JudgeAxis):
                case nameof(GraphNodeViewModel.IsXyCombined):
                    this.RaisePropertyChanged(nameof(ShowJudgeRangeY));
                    this.RaisePropertyChanged(nameof(JudgeRangeSummaryText));
                    this.RaisePropertyChanged(nameof(JudgeRangeLabelText));
                    this.RaisePropertyChanged(nameof(JudgeRangeYLabelText));
                    this.RaisePropertyChanged(nameof(JudgeRangeYSegments));
                    this.RaisePropertyChanged(nameof(HasJudgeRangeYSegments));
                    break;
                case nameof(GraphNodeViewModel.CurveOutputShowOnChart):
                    this.RaisePropertyChanged(nameof(ShowOnChart));
                    this.RaisePropertyChanged(nameof(ShowOnChartStateText));
                    break;
                case nameof(GraphNodeViewModel.CurveOutputShowEnvelope):
                    // 参数在任一处变更（编辑页参数区 / 节点编辑大页 / 撤销）都经这条回升通路刷新悬浮卡开关
                    this.RaisePropertyChanged(nameof(ShowEnvelope));
                    this.RaisePropertyChanged(nameof(ShowEnvelopeStateText));
                    break;
                case nameof(GraphNodeViewModel.HasParameterItems):
                    RaiseEnvelopeParametersChanged();
                    break;
            }
        }

        /// <summary>参数项集合重建（换工具/撤销）后刷新包络参数行</summary>
        private void OnParameterItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            RaiseEnvelopeParametersChanged();

        private void RaiseEnvelopeParametersChanged()
        {
            this.RaisePropertyChanged(nameof(EnvelopeParameters));
            this.RaisePropertyChanged(nameof(HasEnvelopeParameters));
            this.RaisePropertyChanged(nameof(ShowEnvelope));
            // 同一批参数项同时决定「范围参数」组：换工具/撤销后两组的行都可能变
            this.RaisePropertyChanged(nameof(RangeParameters));
            this.RaisePropertyChanged(nameof(HasRangeParameters));
            this.RaisePropertyChanged(nameof(ShowRangeParameters));
            // 摘要组是「排除掉快捷编辑项」的结果，同一批参数项变了它也会变
            this.RaisePropertyChanged(nameof(SummaryParameters));
            this.RaisePropertyChanged(nameof(HasSummaryParameters));
            this.RaisePropertyChanged(nameof(ShowNoParameterHint));
        }

        private void OnInputCurvePropertyChanged(object? sender, PropertyChangedEventArgs e) => RaiseInputCurveState();

        private void RaiseInputCurveState()
        {
            this.RaisePropertyChanged(nameof(CanImport));
            this.RaisePropertyChanged(nameof(HasCurve));
            this.RaisePropertyChanged(nameof(ImportStatusText));
            this.RaisePropertyChanged(nameof(ImportErrorText));
            this.RaisePropertyChanged(nameof(HasImportError));
            this.RaisePropertyChanged(nameof(IsCurveVisible));
            this.RaisePropertyChanged(nameof(IsCurveVisibleStateText));
            this.RaisePropertyChanged(nameof(ImportCommand));
            this.RaisePropertyChanged(nameof(ClearImportCommand));
        }

        /// <summary>解绑节点与曲线事件（预览窗关闭时调用，避免节点 VM 持有已关闭窗口的引用链）</summary>
        public void Dispose()
        {
            _node.PropertyChanged -= OnNodePropertyChanged;
            _node.ParameterItems.CollectionChanged -= OnParameterItemsChanged;
            if (_inputCurve is not null)
            {
                _inputCurve.PropertyChanged -= OnInputCurvePropertyChanged;
                _inputCurve = null;
            }
        }
    }
}
