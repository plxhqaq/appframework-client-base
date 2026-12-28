using System.Collections.ObjectModel;
using System.Globalization;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Correction;
using AppFramework.Data.Processing.Tools.Shared;
using AppFramework.Model.Archive;
using AppFramework.Services;
using AppFramework.UI.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 节点卡标题左侧状态灯的判定结果（四态唯一来源：卡片标题条与悬浮卡共用同一口径）。
    /// 优先级：<see cref="Disabled"/>（灰）&gt; <see cref="Invalid"/>（红）&gt; <see cref="Hidden"/>（黄）&gt; <see cref="Normal"/>（绿）；
    /// 禁用优先是因为禁用节点本就不参与校验，避免出现「已关闭却报警」的自相矛盾。
    /// </summary>
    public enum GraphNodeStatus
    {
        /// <summary>绿：启用、无归属异常、未隐藏</summary>
        Normal,

        /// <summary>灰：已禁用（不参与执行，不是错误）</summary>
        Disabled,

        /// <summary>红：启用但存在归属本节点的校验错误</summary>
        Invalid,

        /// <summary>黄：输出类节点已设为隐藏显示（仍参与计算，只是不出现在结果/界面）</summary>
        Hidden
    }

    /// <summary>
    /// 图节点 VM：转发 <see cref="GraphNode"/> 字段（直接写回档案副本对象）。
    /// 画布位置（EditorX/Y）双向绑定驱动 Canvas 定位与连线几何重算；
    /// 节点名唯一性/判定范围格式即时校验；工具切换时按参数目录重建编辑项；
    /// 输出节点专有测试项字段（判定轴/判定范围/补偿/分级/启停）。
    /// </summary>
    public class GraphNodeViewModel : ViewModelBase, IGraphCanvasNode
    {
        private readonly GraphEditorViewModel _owner;

        /// <summary>节点定义（档案副本内对象引用，转发属性直接写回）</summary>
        public GraphNode Node { get; }

        #region 基本属性（转发 + 校验）

        /// <summary>节点唯一标识（编辑器生成，不可变）</summary>
        public string Id => Node.Id;

        /// <summary>节点类型（不可变；新增节点时由编辑器按工具分区决定）</summary>
        public NodeKind Kind => Node.Kind;

        /// <summary>是否输出节点（测试项）</summary>
        public bool IsOutput => Node.Kind == NodeKind.Output;

        /// <summary>是否数据源节点</summary>
        public bool IsSource => Node.Kind == NodeKind.Source;

        /// <summary>是否数据持久化节点（数据链终点，收集上游输出用于保存）</summary>
        public bool IsPersistence => Node.Kind == NodeKind.Persistence;

        /// <summary>是否后处理输出节点（界面显示类处理：当前为曲线输出，曲线仍透传下游）</summary>
        public bool IsPostOutput => Node.Kind == NodeKind.PostOutput;

        /// <summary>是否可选工具的节点（输入适配器/算法/数据校正/后处理输出/数据持久化）</summary>
        public bool HasToolSlot => Node.Kind is NodeKind.InputAdapter or NodeKind.Algorithm or NodeKind.Correction
            or NodeKind.PostOutput or NodeKind.Persistence;

        /// <summary>是否绘制左侧输入端口（Source 无上游）</summary>
        public bool HasInputPort => Node.Kind != NodeKind.Source;

        /// <summary>是否绘制右侧输出端口（数据持久化为终点无下游；输出节点可连持久化）</summary>
        public bool HasOutputPort => Node.Kind != NodeKind.Persistence;

        /// <summary>所属编辑器（节点右键菜单 Command 绑定用）</summary>
        public GraphEditorViewModel Owner => _owner;

        /// <summary>按名推断指定节点的输出类型（类型徽章/轴选择可用性）</summary>
        internal DataKind GetUpstreamOutputKind(string nodeName) => _owner.InferNodeOutputKind(nodeName);

        /// <summary>本节点输出类型显示文本（属性面板“输出类型”行；随图结构变化刷新）</summary>
        public string OutputKindDisplayText
        {
            get
            {
                string label = LanguageManager.Instance["ARC_GraphOutputKind"];
                return label.Length > 0
                    ? $"{label}: {KindText(InferSelfOutputKind())}"
                    : KindText(InferSelfOutputKind());
            }
        }

        /// <summary>推断本节点输出类型（工具节点递归推断；数据源→曲线、输出→测试项结果、持久化→无输出）</summary>
        internal DataKind InferSelfOutputKind() => Node.Kind switch
        {
            NodeKind.Source => DataKind.Curve,
            NodeKind.Output => DataKind.TestItem,
            NodeKind.Persistence => DataKind.None,
            _ => _owner.InferNodeOutputKind(Node.Name)
        };

        /// <summary>推断首个上游节点的输出类型（输出节点透传上游传入类型；无上游→None）</summary>
        private DataKind InferUpstreamOutputKind()
        {
            foreach (string inputId in Node.InputIds)
            {
                GraphNodeViewModel? upstream = _owner.GetNode(inputId);
                if (upstream is null)
                {
                    continue;
                }

                DataKind kind = upstream.InferSelfOutputKind();
                if (kind != DataKind.None)
                {
                    return kind;
                }
            }
            return DataKind.None;
        }

        /// <summary>输出类型文本（曲线/点/值/字符串/测试项结果；未知→未配置）</summary>
        internal static string KindText(DataKind kind) => kind switch
        {
            DataKind.Curve => LanguageManager.Instance["ARC_KindCurve"],
            DataKind.Points => LanguageManager.Instance["ARC_KindPoints"],
            DataKind.Value => LanguageManager.Instance["ARC_KindValue"],
            DataKind.String => LanguageManager.Instance["ARC_KindString"],
            DataKind.TestItem => LanguageManager.Instance["ARC_KindTestItem"],
            _ => LanguageManager.Instance["ARC_KindNone"]
        };

        /// <summary>分区显示名（画布泳道徽章）</summary>
        public string KindDisplayText => Node.Kind switch
        {
            NodeKind.Source => LanguageManager.Instance["ARC_GraphZoneSource"],
            NodeKind.InputAdapter => LanguageManager.Instance["ARC_GraphZoneInputAdapter"],
            NodeKind.Algorithm => LanguageManager.Instance["ARC_GraphZoneAlgorithm"],
            NodeKind.Correction => LanguageManager.Instance["ARC_GraphZoneCorrection"],
            // 后处理输出与测试项输出同属“后处理输出”分区（徽章文案复用，不另开语言键）
            NodeKind.PostOutput => LanguageManager.Instance["ARC_GraphZoneOutput"],
            NodeKind.Output => LanguageManager.Instance["ARC_GraphZoneOutput"],
            NodeKind.Persistence => LanguageManager.Instance["ARC_GraphZonePersistence"],
            _ => Node.Kind.ToString()
        };

        private string _name;
        /// <summary>节点名称（图内唯一；输出节点即前端显示的测试项名称）</summary>
        public string Name
        {
            get => _name;
            set
            {
                value ??= string.Empty;
                if (_name == value)
                {
                    return;
                }
                _name = value;
                Node.Name = value;
                this.RaisePropertyChanged(nameof(Name));
                // 改名影响所有引用此节点的候选显示与唯一性校验
                _owner.OnNodeNameChanged();
                NotifyDirty();
            }
        }

        private string _nodeNameError = string.Empty;
        /// <summary>节点名校验错误（空串表示无错误）</summary>
        public string NodeNameError
        {
            get => _nodeNameError;
            private set
            {
                if (_nodeNameError != value)
                {
                    _nodeNameError = value;
                    this.RaisePropertyChanged(nameof(NodeNameError));
                    this.RaisePropertyChanged(nameof(HasNodeNameError));
                }
            }
        }

        /// <summary>节点名存在校验错误</summary>
        public bool HasNodeNameError => _nodeNameError.Length > 0;

        /// <summary>工具唯一标识（变更时按参数目录重建编辑项）</summary>
        public string? ToolId
        {
            get => Node.ToolId;
            set
            {
                if (Node.ToolId == value)
                {
                    return;
                }
                Node.ToolId = value;
                this.RaisePropertyChanged(nameof(ToolId));
                RebuildParameterItems();
                RefreshParameterVisibility();
                RefreshCorrectionState(parametersChanged: false);
                this.RaisePropertyChanged(nameof(ToolDisplayName));
                this.RaisePropertyChanged(nameof(ToolDescription));
                this.RaisePropertyChanged(nameof(SubtitleText));
                this.RaisePropertyChanged(nameof(IsCurveDisplayNode));
                this.RaisePropertyChanged(nameof(ShowStandardCurveBlock));
                // 工具切换可能改变本节点输出类型/输入约束：全量重推断 + 重校验
                _owner.NotifyGraphSemanticsChanged();
                NotifyDirty();
            }
        }

        /// <summary>工具显示名（未注册时回退 ToolId）</summary>
        public string ToolDisplayName => _owner.GetTool(Node.ToolId)?.DisplayName ?? Node.ToolId ?? string.Empty;

        /// <summary>工具说明（注册表 Description 原文直显）</summary>
        public string ToolDescription => _owner.GetTool(Node.ToolId)?.Description ?? string.Empty;

        /// <summary>节点副标题（画布节点内容行：工具名/输入曲线名/输出项说明）</summary>
        public string SubtitleText => Node.Kind switch
        {
            NodeKind.Source => SourceSubtitle(),
            NodeKind.Output => LanguageManager.Instance["ARC_GraphOutputItem"],
            _ => ToolDisplayName
        };

        /// <summary>数据源节点绑定的输入曲线键（"Go"/"Back"/"Total"）</summary>
        public string? InputKey
        {
            get => Node.InputKey;
            set
            {
                if (Node.InputKey == value)
                {
                    return;
                }
                Node.InputKey = value;
                DataKind kind = _owner.ResolveSourceKind(value);
                Node.SourceKind = kind == DataKind.Curve ? DataKind.None : kind;
                this.RaisePropertyChanged(nameof(InputKey));
                NotifyDirty();
            }
        }

        private IReadOnlyList<CurveOptionViewModel> _inputKeyCandidates = [];
        /// <summary>数据源输入曲线键候选（构造时取自所属编辑器注入的模块数据源清单）</summary>
        public IReadOnlyList<CurveOptionViewModel> InputKeyCandidates => _inputKeyCandidates;

        /// <summary>判定轴候选（输出节点；X/Y 字面值 + X/Y 组合判定本地化显示）</summary>
        public IReadOnlyList<CurveOptionViewModel> JudgeAxisOptions =>
        [
            new CurveOptionViewModel { Value = "X", Display = "X" },
            new CurveOptionViewModel { Value = "Y", Display = "Y" },
            new CurveOptionViewModel { Value = "XAndY", Display = LanguageManager.Instance["ARC_Option_XYCombined"] }
        ];

        /// <summary>
        /// 是否启用该节点。关闭后的完整语义（引擎与校验器共用 GraphEffectiveView 同一口径）：
        /// ① 本节点不参与执行，其自身配置错误也不再让整图判非法；
        /// ② 指向本节点的连线视为断开，下游收不到这一路输入；下游若因此失去全部输入，
        ///   也随本节点一并退出执行（不再把整图拖成非法，也不产失败测试项影响总结果）；
        /// ③ 输出节点关闭即该测试项不判定、不产出、不在工位占位，也不计入总结果与总等级；
        /// ④ 例外：校正与滤波节点关闭属「直通」（<see cref="IsDisabledPassThrough"/>）——本节点不执行，
        ///    但数据原样交给下游，链路不断。
        /// </summary>
        public bool Enabled
        {
            get => Node.Enabled;
            set
            {
                if (Node.Enabled == value)
                {
                    return;
                }
                Node.Enabled = value;
                this.RaisePropertyChanged(nameof(Enabled));
                this.RaisePropertyChanged(nameof(IsDisabled));
                RaiseStatusChanged();
                // 禁用会改变总等级来源的有效性（面板黄字提示）与校验结果（有效图口径），都需跟随刷新
                this.RaisePropertyChanged(nameof(IsOverallLevelSource));
                _owner.RefreshValidation();   // 有效图口径：禁用节点不再贡献错误，禁用提示也要重算
                NotifyDirty();
            }
        }

        /// <summary>已禁用（画布「已禁用」徽标与输出管理置灰共用；Enabled 的取反包装）</summary>
        public bool IsDisabled => !Node.Enabled;

        /// <summary>
        /// 是否「禁用但直通」的节点（校正 / 滤波）：它们只对数据加工一下，禁用 = 这轮不加工，数据原样流向下一环。
        /// 用于连线观感：这类节点的连线不算断开，不能画成失效边。
        /// 口径唯一来源：<see cref="GraphEffectiveView.IsPassThrough"/>（与引擎/校验器同一份）。
        /// </summary>
        public bool IsDisabledPassThrough => GraphEffectiveView.IsPassThrough(Node);

        private double _editorX;
        /// <summary>画布 X 坐标（拖动实时写回，重开档案保持布局）</summary>
        public double EditorX
        {
            get => _editorX;
            set
            {
                if (Math.Abs(_editorX - value) < 0.01)
                {
                    return;
                }
                _editorX = value;
                Node.EditorX = value;
                this.RaisePropertyChanged(nameof(EditorX));
                NotifyDirty();
            }
        }

        private double _editorY;
        /// <summary>画布 Y 坐标（拖动实时写回，重开档案保持布局）</summary>
        public double EditorY
        {
            get => _editorY;
            set
            {
                if (Math.Abs(_editorY - value) < 0.01)
                {
                    return;
                }
                _editorY = value;
                Node.EditorY = value;
                this.RaisePropertyChanged(nameof(EditorY));
                NotifyDirty();
            }
        }

        private bool _isSelected;
        /// <summary>画布选中态（点击节点/属性面板联动）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                this.RaiseAndSetIfChanged(ref _isSelected, value);
                this.RaisePropertyChanged(nameof(ShowHideDisplayInCard));
            }
        }

        private bool _isEditorOpen;
        /// <summary>
        /// 节点编辑大窗是否已打开（仅由 View 侧 <c>GraphEditorView.OpenNodeEditor</c> 在开窗/闭窗时写回）。
        /// 与选中态一起控制悬浮卡片：<c>IsEditorOpen=true</c> 时卡片完全隐退，避免与大窗重复展示。
        /// </summary>
        public bool IsEditorOpen
        {
            get => _isEditorOpen;
            set => this.RaiseAndSetIfChanged(ref _isEditorOpen, value);
        }

        private bool _isWindowActive = true;
        /// <summary>
        /// 宿主窗当前是否处于前台激活态（仅由 <c>GraphEditorView</c> 的 Window.Activated/Deactivated 回调写回）。
        /// WPF <c>Popup</c> 开屏后属于独立 HWND，当前应用失活时仍会遮住其他应用（特别在 StaysOpen=True 的选中固定卡片上）；
        /// 本标志供悬浮卡片触发器读取：失活时自动收起，重新激活后如果仍处于选中态会自然恢复 → 达到“仅在应用内置顶”的语义。
        /// </summary>
        public bool IsWindowActive
        {
            get => _isWindowActive;
            set => this.RaiseAndSetIfChanged(ref _isWindowActive, value);
        }

        private bool _isDragging;
        /// <summary>
        /// 节点拖动中（仅由 <c>GraphEditorView.OnNodeDragStarted/DragCompleted</c> 开/收）。<br/>
        /// Popup 的 <c>PlacementTarget</c> 固定后，拖动时卡片会“追”不上实时位置而短暂盖住卡自身或与卡新位置的连线目标；
        /// 因此与 <c>IsEditorOpen/IsWindowActive</c> 同层追加一个“拖动中一律隐退”的触发器。DragCompleted 后自动重入。
        /// </summary>
        public bool IsDragging
        {
            get => _isDragging;
            set => this.RaiseAndSetIfChanged(ref _isDragging, value);
        }

        private bool _isFocusDimmed;
        /// <summary>
        /// 聚焦淡化态：聚焦模式下不属当前链路（锚点的全部祖先/后代）的节点降不透明度，而不是隐藏。
        /// 淡化保留上下文与可点击性（用户可点另一节点看详情，聚焦锚点不变）。
        /// </summary>
        public bool IsFocusDimmed
        {
            get => _isFocusDimmed;
            set => this.RaiseAndSetIfChanged(ref _isFocusDimmed, value);
        }

        private bool _isFocusAnchor;
        /// <summary>聚焦锚点（当前聚焦链路的根节点）：画布上加主色描边，与「选中态」视觉分层。</summary>
        public bool IsFocusAnchor
        {
            get => _isFocusAnchor;
            set => this.RaiseAndSetIfChanged(ref _isFocusAnchor, value);
        }

        #endregion

        #region 输出节点（测试项）专有属性

        /// <summary>判定轴（上游输出点集时用 X 还是 Y 参与判定）</summary>
        public JudgeAxis JudgeAxis
        {
            get => Node.JudgeAxis;
            set
            {
                if (Node.JudgeAxis == value)
                {
                    return;
                }
                Node.JudgeAxis = value;
                this.RaisePropertyChanged(nameof(JudgeAxis));
                this.RaisePropertyChanged(nameof(IsXyCombined));
                this.RaisePropertyChanged(nameof(IsLevelAxisVisible));
                NotifyDirty();
            }
        }

        /// <summary>是否 X/Y 组合判定（Y 判定范围行显示用）</summary>
        public bool IsXyCombined => Node.JudgeAxis == JudgeAxis.XAndY;

        /// <summary>输出轴（点类型输出：单独 X / 单独 Y / X 和 Y 同时输出）</summary>
        public OutputAxis OutputAxis
        {
            get => Node.OutputAxis;
            set
            {
                if (Node.OutputAxis == value)
                {
                    return;
                }
                Node.OutputAxis = value;
                this.RaisePropertyChanged(nameof(OutputAxis));
                this.RaisePropertyChanged(nameof(ShowXLabelRow));
                this.RaisePropertyChanged(nameof(ShowYLabelRow));
                NotifyDirty();
            }
        }

        /// <summary>输出轴候选（X/Y/X 和 Y 组合）</summary>
        public IReadOnlyList<CurveOptionViewModel> OutputAxisOptions =>
        [
            new CurveOptionViewModel { Value = "X", Display = "X" },
            new CurveOptionViewModel { Value = "Y", Display = "Y" },
            new CurveOptionViewModel { Value = "XAndY", Display = LanguageManager.Instance["ARC_Option_XYCombined"] }
        ];

        /// <summary>图表标点显示（点类型输出；false=不显示标点）</summary>
        public bool MarkerVisible
        {
            get => Node.MarkerVisible;
            set
            {
                if (Node.MarkerVisible == value)
                {
                    return;
                }
                Node.MarkerVisible = value;
                this.RaisePropertyChanged(nameof(MarkerVisible));
                NotifyDirty();
            }
        }

        /// <summary>图表标注文字显示（点类型输出；false=仅显示标点）</summary>
        public bool MarkerShowLabel
        {
            get => Node.MarkerShowLabel;
            set
            {
                if (Node.MarkerShowLabel == value)
                {
                    return;
                }
                Node.MarkerShowLabel = value;
                this.RaisePropertyChanged(nameof(MarkerShowLabel));
                NotifyDirty();
            }
        }

        /// <summary>图表标点颜色（空串=自动：按判定结果 OK 绿/NG 红）</summary>
        public string MarkerColor
        {
            get => Node.MarkerColor ?? string.Empty;
            set
            {
                string current = Node.MarkerColor ?? string.Empty;
                string? resolved = ColorPaletteManager.ResolveSelection(value, current);
                if (resolved is null)
                {
                    this.RaisePropertyChanged(nameof(MarkerColor));
                    return;
                }

                resolved = resolved.Length == 0 ? string.Empty : ColorEntry.Normalize(resolved);
                if (current == resolved)
                {
                    return;
                }
                Node.MarkerColor = resolved.Length == 0 ? null : resolved;
                _markerColorOptions = null;
                this.RaisePropertyChanged(nameof(MarkerColor));
                this.RaisePropertyChanged(nameof(MarkerColorOptions));
                NotifyDirty();
            }
        }

        /// <summary>图表标注文字颜色（空串=跟随标点颜色）</summary>
        public string MarkerLabelColor
        {
            get => Node.MarkerLabelColor ?? string.Empty;
            set
            {
                string current = Node.MarkerLabelColor ?? string.Empty;
                string? resolved = ColorPaletteManager.ResolveSelection(value, current);
                if (resolved is null)
                {
                    this.RaisePropertyChanged(nameof(MarkerLabelColor));
                    return;
                }

                resolved = resolved.Length == 0 ? string.Empty : ColorEntry.Normalize(resolved);
                if (current == resolved)
                {
                    return;
                }
                Node.MarkerLabelColor = resolved.Length == 0 ? null : resolved;
                _markerLabelColorOptions = null;
                this.RaisePropertyChanged(nameof(MarkerLabelColor));
                this.RaisePropertyChanged(nameof(MarkerLabelColorOptions));
                NotifyDirty();
            }
        }

        /// <summary>标点颜色选项（自动=按判定结果 + 命名色板 + 「自定义...」，随色板版本/当前值重建）</summary>
        private IReadOnlyList<NamedColorOptionViewModel>? _markerColorOptions;
        private int _markerColorOptionsVersion = -1;
        public IReadOnlyList<NamedColorOptionViewModel> MarkerColorOptions
        {
            get
            {
                if (_markerColorOptions is null || _markerColorOptionsVersion != ColorPaletteManager.Version)
                {
                    _markerColorOptions = ColorPaletteManager.BuildOptions(LanguageManager.Instance["ARC_MarkerColorAuto"], MarkerColor);
                    _markerColorOptionsVersion = ColorPaletteManager.Version;
                }

                return _markerColorOptions;
            }
        }

        /// <summary>标注文字颜色选项（跟随=取标点颜色 + 命名色板 + 「自定义...」，随色板版本/当前值重建）</summary>
        private IReadOnlyList<NamedColorOptionViewModel>? _markerLabelColorOptions;
        private int _markerLabelColorOptionsVersion = -1;
        public IReadOnlyList<NamedColorOptionViewModel> MarkerLabelColorOptions
        {
            get
            {
                if (_markerLabelColorOptions is null || _markerLabelColorOptionsVersion != ColorPaletteManager.Version)
                {
                    _markerLabelColorOptions = ColorPaletteManager.BuildOptions(LanguageManager.Instance["ARC_MarkerLabelColorAuto"], MarkerLabelColor);
                    _markerLabelColorOptionsVersion = ColorPaletteManager.Version;
                }

                return _markerLabelColorOptions;
            }
        }

        /// <summary>分级基准轴（XAndY 组合判定时以哪个轴的值分级）</summary>
        public LevelAxis LevelAxis
        {
            get => Node.LevelAxis;
            set
            {
                if (Node.LevelAxis == value)
                {
                    return;
                }
                Node.LevelAxis = value;
                this.RaisePropertyChanged(nameof(LevelAxis));
                NotifyDirty();
            }
        }

        /// <summary>分级基准轴候选（X/Y）</summary>
        public IReadOnlyList<CurveOptionViewModel> LevelAxisOptions =>
        [
            new CurveOptionViewModel { Value = "X", Display = "X" },
            new CurveOptionViewModel { Value = "Y", Display = "Y" }
        ];

        private DataKind _upstreamKind;
        /// <summary>首个上游推断输出类型（输出面板可见性派生源；由编辑器刷新）</summary>
        public DataKind UpstreamKind
        {
            get => _upstreamKind;
            private set
            {
                if (_upstreamKind == value)
                {
                    return;
                }
                _upstreamKind = value;
                this.RaisePropertyChanged(nameof(UpstreamKind));
                this.RaisePropertyChanged(nameof(UpstreamIsPoints));
                this.RaisePropertyChanged(nameof(UpstreamIsValue));
                this.RaisePropertyChanged(nameof(ShowOutputAxisRow));
                this.RaisePropertyChanged(nameof(ShowXLabelRow));
                this.RaisePropertyChanged(nameof(ShowYLabelRow));
                this.RaisePropertyChanged(nameof(ShowValueLabelRow));
                this.RaisePropertyChanged(nameof(IsLevelAxisVisible));
            }
        }

        /// <summary>首个上游输出为点类型（判定轴/输出轴/逐轴补偿/命名行显示用）</summary>
        public bool UpstreamIsPoints => _upstreamKind == DataKind.Points;

        /// <summary>首个上游输出为值类型（值补偿/值命名行优先显示依据）</summary>
        public bool UpstreamIsValue => _upstreamKind == DataKind.Value;

        /// <summary>输出轴行显示（点类型输出可选项）</summary>
        public bool ShowOutputAxisRow => UpstreamIsPoints;

        /// <summary>X 命名行显示（点输出且输出轴包含 X）</summary>
        public bool ShowXLabelRow => UpstreamIsPoints && Node.OutputAxis is OutputAxis.X or OutputAxis.XAndY;

        /// <summary>Y 命名行显示（点输出且输出轴包含 Y）</summary>
        public bool ShowYLabelRow => UpstreamIsPoints && Node.OutputAxis is OutputAxis.Y or OutputAxis.XAndY;

        /// <summary>值命名行显示（非点类型输出）</summary>
        public bool ShowValueLabelRow => !UpstreamIsPoints;

        /// <summary>分级基准轴行显示（点输出且 X/Y 组合判定）</summary>
        public bool IsLevelAxisVisible => UpstreamIsPoints && IsXyCombined;

        /// <summary>刷新首个上游推断类型（连线增删/装载后由 RefreshCandidates 调用）</summary>
        private void RefreshUpstreamKind()
        {
            UpstreamKind = InferUpstreamOutputKind();
        }

        /// <summary>
        /// 本输出项是否参与总结果判定（取代旧的「忽略判定」反向开关）；
        /// 与/或逻辑与参与集合都在画布「输出管理」里统一设置，禁用的输出项天然不参与（引擎根本不执行它）
        /// </summary>
        public bool ParticipateInOverallJudge
        {
            get => Node.ParticipateInOverallJudge;
            set
            {
                if (Node.ParticipateInOverallJudge == value)
                {
                    return;
                }
                // 参与判定属输出管理设置（与 SortNumber 同一范式）：写值前先入栈，撤销能成对回退
                _owner.PushStructureForOutputManageChange();
                Node.ParticipateInOverallJudge = value;
                this.RaisePropertyChanged(nameof(ParticipateInOverallJudge));
                NotifyDirty();
            }
        }

        /// <summary>是否在结果列表隐藏显示</summary>
        public bool IsHidden
        {
            get => Node.IsHidden;
            set
            {
                if (Node.IsHidden == value)
                {
                    return;
                }
                Node.IsHidden = value;
                this.RaisePropertyChanged(nameof(IsHidden));
                this.RaisePropertyChanged(nameof(HideDisplay));
                this.RaisePropertyChanged(nameof(ShowHiddenBadge));
                RaiseStatusChanged();
                NotifyDirty();
            }
        }

        /// <summary>本节点是否支持「隐藏显示」开关（仅输出类：测试项输出 / 曲线输出）</summary>
        public bool ShowHideDisplay => IsOutput || IsPostOutput;

        /// <summary>悬浮卡片内「隐藏显示」行可见性（选中 + 输出类，避免在 XAML 里写 AND）</summary>
        public bool ShowHideDisplayInCard => IsSelected && ShowHideDisplay;

        /// <summary>
        /// 统一「隐藏显示」开关（打开=隐藏）：测试项输出直映 <see cref="IsHidden"/>；
        /// 曲线输出直映 <c>!CurveOutputShowOnChart</c>（原「显示到界面」取反）。仅 UI 桥接，不新增持久字段。
        /// </summary>
        public bool HideDisplay
        {
            get => IsOutput ? Node.IsHidden : IsPostOutput && !CurveOutputShowOnChart;
            set
            {
                if (IsOutput)
                {
                    IsHidden = value;
                }
                else if (IsPostOutput)
                {
                    CurveOutputShowOnChart = !value;
                }

                this.RaisePropertyChanged(nameof(HideDisplay));
                RaiseStatusChanged();
            }
        }

        /// <summary>
        /// 节点卡标题左侧状态灯口径（卡片标题条与悬浮卡共用，XAML 只做颜色映射）：
        /// 已禁用 → 灰；有归属异常 → 红；输出类已隐藏显示 → 黄；其余 → 绿。
        /// 隐藏态只对输出类成立：测试项输出看 <see cref="IsHidden"/>，曲线输出看 <c>!CurveOutputShowOnChart</c>。
        /// </summary>
        public GraphNodeStatus Status => IsDisabled
            ? GraphNodeStatus.Disabled
            : IsInvalid
                ? GraphNodeStatus.Invalid
                : HideDisplay ? GraphNodeStatus.Hidden : GraphNodeStatus.Normal;

        /// <summary>状态灯随启用/校验/隐藏三者任一变化重通知（三处入口共用，避免漏通知导致灯停在旧色）</summary>
        private void RaiseStatusChanged() => this.RaisePropertyChanged(nameof(Status));

        /// <summary>
        /// 标题条右侧「已隐藏」徽标显示依据（与状态灯的 Hidden 黄灯同源，两者并存：灯给一眼状态、徽章给文字确认）。
        /// 仅在输出类已隐藏且既无异常也无禁用时显示：异常以红色行徽章为准，禁用由灰灯 + 整体弱化表达，
        /// 后两者命中时不重复占徽章位。
        /// </summary>
        public bool ShowHiddenBadge => HideDisplay && !IsInvalid && !IsDisabled;

        private string _judgeRangeText = string.Empty;
        /// <summary>判定范围文本（空串表示不判定；即时格式校验）</summary>
        public string JudgeRangeText
        {
            get => _judgeRangeText;
            set
            {
                value ??= string.Empty;
                if (_judgeRangeText == value)
                {
                    return;
                }
                _judgeRangeText = value;
                Node.JudgeRange = value.Length == 0 ? null : value;
                this.RaisePropertyChanged(nameof(JudgeRangeText));
                this.RaisePropertyChanged(nameof(JudgeRangeSegments));
                this.RaisePropertyChanged(nameof(HasJudgeRangeSummary));
                JudgeRangeError = IsRangeTextValid(value)
                    ? string.Empty
                    : LanguageManager.Instance["ARC_JudgeRangeInvalid"];
                NotifyDirty();
            }
        }

        private string _judgeRangeError = string.Empty;
        /// <summary>判定范围格式错误（空串表示无错误）</summary>
        public string JudgeRangeError
        {
            get => _judgeRangeError;
            private set
            {
                if (_judgeRangeError != value)
                {
                    _judgeRangeError = value;
                    this.RaisePropertyChanged(nameof(JudgeRangeError));
                    this.RaisePropertyChanged(nameof(HasJudgeRangeError));
                }
            }
        }

        /// <summary>判定范围存在格式错误</summary>
        public bool HasJudgeRangeError => _judgeRangeError.Length > 0;

        /// <summary>判定范围的合法段摘要（输入框下方 chips）</summary>
        public IReadOnlyList<string> JudgeRangeSegments => RangeSummary.Of(_judgeRangeText);

        /// <summary>存在可展示的判定范围段摘要</summary>
        public bool HasJudgeRangeSummary => JudgeRangeSegments.Count > 0;

        private string _judgeRangeYText = string.Empty;
        /// <summary>Y 判定范围文本（XAndY 组合判定时；空串表示 Y 不限制；即时格式校验）</summary>
        public string JudgeRangeYText
        {
            get => _judgeRangeYText;
            set
            {
                value ??= string.Empty;
                if (_judgeRangeYText == value)
                {
                    return;
                }
                _judgeRangeYText = value;
                Node.JudgeRangeY = value.Length == 0 ? null : value;
                this.RaisePropertyChanged(nameof(JudgeRangeYText));
                this.RaisePropertyChanged(nameof(JudgeRangeYSegments));
                this.RaisePropertyChanged(nameof(HasJudgeRangeYSummary));
                JudgeRangeYError = IsRangeTextValid(value)
                    ? string.Empty
                    : LanguageManager.Instance["ARC_JudgeRangeInvalid"];
                NotifyDirty();
            }
        }

        private string _judgeRangeYError = string.Empty;
        /// <summary>Y 判定范围格式错误（空串表示无错误）</summary>
        public string JudgeRangeYError
        {
            get => _judgeRangeYError;
            private set
            {
                if (_judgeRangeYError != value)
                {
                    _judgeRangeYError = value;
                    this.RaisePropertyChanged(nameof(JudgeRangeYError));
                    this.RaisePropertyChanged(nameof(HasJudgeRangeYError));
                }
            }
        }

        /// <summary>Y 判定范围存在格式错误</summary>
        public bool HasJudgeRangeYError => _judgeRangeYError.Length > 0;

        /// <summary>Y 判定范围的合法段摘要（输入框下方 chips）</summary>
        public IReadOnlyList<string> JudgeRangeYSegments => RangeSummary.Of(_judgeRangeYText);

        /// <summary>存在可展示的 Y 判定范围段摘要</summary>
        public bool HasJudgeRangeYSummary => JudgeRangeYSegments.Count > 0;

        /// <summary>打开 X 判定范围可视化编辑器命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenJudgeRangeEditorCommand { get; }

        /// <summary>打开 Y 判定范围可视化编辑器命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenJudgeRangeYEditorCommand { get; }

        /// <summary>点输出 X 命名（空串显示默认"X"）</summary>
        public string XLabelText
        {
            get => Node.XLabel ?? string.Empty;
            set
            {
                value ??= string.Empty;
                if ((Node.XLabel ?? string.Empty) == value)
                {
                    return;
                }
                Node.XLabel = value.Length == 0 ? null : value;
                this.RaisePropertyChanged(nameof(XLabelText));
                NotifyDirty();
            }
        }

        /// <summary>点输出 Y 命名（空串显示默认"Y"）</summary>
        public string YLabelText
        {
            get => Node.YLabel ?? string.Empty;
            set
            {
                value ??= string.Empty;
                if ((Node.YLabel ?? string.Empty) == value)
                {
                    return;
                }
                Node.YLabel = value.Length == 0 ? null : value;
                this.RaisePropertyChanged(nameof(YLabelText));
                NotifyDirty();
            }
        }

        /// <summary>值输出命名（空串显示通用值名）</summary>
        public string ValueLabelText
        {
            get => Node.ValueLabel ?? string.Empty;
            set
            {
                value ??= string.Empty;
                if ((Node.ValueLabel ?? string.Empty) == value)
                {
                    return;
                }
                Node.ValueLabel = value.Length == 0 ? null : value;
                this.RaisePropertyChanged(nameof(ValueLabelText));
                NotifyDirty();
            }
        }

        /// <summary>输出项排序号（测试项显示与保存顺序；小号在前）</summary>
        public int SortNumber
        {
            get => Node.SortNumber;
            set
            {
                if (Node.SortNumber == value)
                {
                    return;
                }
                // 排序号属结构字段（不进参数回退范围）：手工改号算一步；
                // 拖动重排由编辑器整批抑制，恢复期只写模型属性不经本 setter
                _owner.PushStructureForSortChange();
                Node.SortNumber = value;
                this.RaisePropertyChanged(nameof(SortNumber));
                this.RaisePropertyChanged(nameof(SortNumberText));
                NotifyDirty();
                _owner.NotifyOutputSortChanged();
            }
        }

        /// <summary>节点标题栏排序号徽章文本（如 "#1"）</summary>
        public string SortNumberText => $"#{Node.SortNumber}";

        /// <summary>
        /// 本输出项是否被指定为总等级来源（输出管理单选；互斥与通知由编辑器统一裁决）。
        /// setter 必须忽略 false：RadioButton 组互斥时「选中新行」会给旧行回写 false，
        /// 若照写就会把刚写进去的来源又清空。
        /// </summary>
        public bool IsOverallLevelSource
        {
            get => _owner.OverallLevelSourceId == Node.Id;
            set
            {
                if (value)
                {
                    _owner.SetOverallLevelSource(Node.Id);
                }
            }
        }

        /// <summary>来源选中态变更通知（绑定为只读 getter，互斥与通知由编辑器发起）</summary>
        internal void RaiseOverallLevelSourceChanged() => this.RaisePropertyChanged(nameof(IsOverallLevelSource));

        #endregion

        #region 曲线输出（输出管理第四段行内编辑）

        /// <summary>曲线输出参数键：显示颜色（与工具/参数目录同键）</summary>
        private const string CurveColorParameterKey = "curveColor";

        /// <summary>曲线输出参数键：是否显示到界面</summary>
        private const string ShowOnChartParameterKey = "showOnChart";

        /// <summary>曲线输出参数键：是否在图表显示包络</summary>
        private const string ShowEnvelopeParameterKey = "showEnvelope";

        /// <summary>
        /// 曲线输出节点的显示颜色（输出管理第四段行内编辑）。
        /// 读写均经工具参数项，与节点编辑页共用同一写回口径（色值写回后参数面板同步）；
        /// 非曲线输出节点/参数未登记时为空串。颜色与勾选是节点参数，参数不入结构快照，
        /// 故本段行内改动不拍快照（与节点编辑页改参数一致，避免只回退一半的假撤销）。
        /// </summary>
        public string CurveOutputColor
        {
            get => FindParameterItem(CurveColorParameterKey) is { } item ? item.TextValue : string.Empty;
            set => WriteCurveOutputColor(value);
        }

        /// <summary>曲线输出色块画刷（非法/缺失回退缺省橙，与工具侧规范化一致）</summary>
        public System.Windows.Media.Brush CurveOutputColorBrush => CreateCurveColorBrush(CurveOutputColor);

        /// <summary>曲线输出颜色下拉选项（命名色板 + 当前自定义色合成项 + 「自定义...」，随色板版本/当前值重建）</summary>
        private IReadOnlyList<NamedColorOptionViewModel>? _curveOutputColorOptions;
        private int _curveOutputColorOptionsVersion = -1;
        public IReadOnlyList<NamedColorOptionViewModel> CurveOutputColorOptions
        {
            get
            {
                if (_curveOutputColorOptions is null || _curveOutputColorOptionsVersion != ColorPaletteManager.Version)
                {
                    _curveOutputColorOptions = ColorPaletteManager.BuildOptions(null, CurveOutputColor);
                    _curveOutputColorOptionsVersion = ColorPaletteManager.Version;
                }

                return _curveOutputColorOptions;
            }
        }

        /// <summary>曲线输出「显示到界面」勾选（写回 showOnChart 参数项）</summary>
        public bool CurveOutputShowOnChart
        {
            get => FindParameterItem(ShowOnChartParameterKey) is { } item && item.BoolValue;
            set
            {
                ToolParameterItemViewModel? item = FindParameterItem(ShowOnChartParameterKey);
                if (item is not null && item.BoolValue != value)
                {
                    item.BoolValue = value;
                    this.RaisePropertyChanged(nameof(HideDisplay));
                    this.RaisePropertyChanged(nameof(ShowHiddenBadge));
                    RaiseStatusChanged();
                }
            }
        }

        /// <summary>曲线输出「显示包络」勾选（写回 showEnvelope 参数项）</summary>
        /// <remarks>
        /// 与 <see cref="CurveOutputShowOnChart"/> 同型的参数桥接：参数项本身不对外发通知，
        /// 预览页悬浮卡的开关需要一条“参数变了”的回升通路（由 <see cref="NotifyParametersChanged"/> 统一重通知）。
        /// </remarks>
        public bool CurveOutputShowEnvelope
        {
            get => FindParameterItem(ShowEnvelopeParameterKey) is { } item && item.BoolValue;
            set
            {
                ToolParameterItemViewModel? item = FindParameterItem(ShowEnvelopeParameterKey);
                if (item is not null && item.BoolValue != value)
                {
                    item.BoolValue = value;
                }
            }
        }

        /// <summary>颜色参数项的写回入口（同值早退，不产生空脏标记）</summary>
        private void WriteCurveOutputColor(string value)
        {
            ToolParameterItemViewModel? item = FindParameterItem(CurveColorParameterKey);
            if (item is not null && item.TextValue != value)
            {
                item.TextValue = value;
            }
        }

        /// <summary>按参数键取本节点已登记的参数编辑项（未登记工具/参数缺失时返回 null）</summary>
        private ToolParameterItemViewModel? FindParameterItem(string key)
        {
            foreach (ToolParameterItemViewModel item in ParameterItems)
            {
                if (string.Equals(item.Descriptor.Key, key, StringComparison.Ordinal))
                {
                    return item;
                }
            }

            return null;
        }

        /// <summary>颜色串→色块画刷（解析失败/空白回退缺省橙；本段无“无色=自动”语义，不像分级色板那样回退透明）</summary>
        private static System.Windows.Media.Brush CreateCurveColorBrush(string color)
        {
            try
            {
                if (System.Windows.Media.ColorConverter.ConvertFromString(color) is System.Windows.Media.Color mediaColor)
                {
                    System.Windows.Media.SolidColorBrush brush = new(mediaColor);
                    brush.Freeze();
                    return brush;
                }
            }
            catch (FormatException)
            {
                // 非法颜色串：预览回退缺省橙
            }

            System.Windows.Media.SolidColorBrush fallback = new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(CurveMath.DefaultCurveColor)!);
            fallback.Freeze();
            return fallback;
        }

        #endregion

        #region 参数与分级

        /// <summary>结构化参数编辑项（按 ToolParameterCatalog 生成）</summary>
        public ObservableCollection<ToolParameterItemViewModel> ParameterItems { get; } = [];

        /// <summary>通用键值参数行（未登记工具兜底）</summary>
        public ObservableCollection<GenericParameterItemViewModel> GenericParameterItems { get; } = [];

        /// <summary>分级规则行（输出节点）</summary>
        public ObservableCollection<LevelRuleViewModel> Levels { get; } = [];

        /// <summary>已有分级规则（右侧概览面板分级区显示依据）</summary>
        public bool HasLevels => Levels.Count > 0;

        /// <summary>分级条数摘要（概览面板一行说清“分级：N 级”；明细在节点编辑窗口）</summary>
        public string LevelSummaryText
        {
            get
            {
                string label = LanguageManager.Instance["ARC_Levels"];
                return $"{label}: {Levels.Count.ToString(CultureInfo.InvariantCulture)}";
            }
        }

        /// <summary>本节点的图校验错误明细（编辑器按 NodeId 分发；禁用的节点由校验器豁免，天然为空）</summary>
        /// <remarks>用可观察集合而非 List：节点编辑窗在打开状态下可能随编辑重算校验，
        /// 绑定 ItemsSource 时集合实例不变，只有 CollectionChanged 能让列表实时刷新。</remarks>
        private readonly ObservableCollection<string> _validationErrors = [];

        /// <summary>校验错误明细（节点编辑窗诊断区与悬浮卡异常行的列表数据源）</summary>
        public IReadOnlyList<string> ValidationErrors => _validationErrors;

        /// <summary>存在归属本节点的校验错误</summary>
        public bool HasValidationErrors => _validationErrors.Count > 0;

        /// <summary>标题条右侧「异常」徽标显示依据（与「已禁用」互斥：禁用节点不参与校验）</summary>
        public bool IsInvalid => HasValidationErrors && Node.Enabled;

        /// <summary>悬浮卡异常行摘要：显示首条错误，多条时附总数（完整明细在节点编辑窗口）</summary>
        public string ValidationErrorSummaryText
        {
            get
            {
                if (_validationErrors.Count == 0)
                {
                    return string.Empty;
                }

                string first = _validationErrors[0];
                return _validationErrors.Count == 1
                    ? first
                    : string.Format(
                        CultureInfo.CurrentCulture,
                        LanguageManager.Instance["ARC_GraphNodeInvalidMore"],
                        first,
                        _validationErrors.Count);
            }
        }

        /// <summary>本节点有需提醒的校验错误（诊断区分显示依据）</summary>
        public bool HasNodeDiagnostics => HasNodeNameError || HasJudgeRangeError || HasJudgeRangeYError || HasValidationErrors;

        /// <summary>追加一条归属本节点的校验错误（编辑器刷新校验时调用）</summary>
        internal void AddValidationError(string message) => _validationErrors.Add(message);

        /// <summary>清空本节点校验错误（每次全量重算前调用）</summary>
        internal void ClearValidationErrors() => _validationErrors.Clear();

        /// <summary>校验错误变化通知（编辑器刷新完后定向通知相关节点，不做无条件全量广播）</summary>
        internal void RaiseValidationErrorsChanged()
        {
            this.RaisePropertyChanged(nameof(ValidationErrors));
            this.RaisePropertyChanged(nameof(ValidationErrorSummaryText));
            this.RaisePropertyChanged(nameof(HasValidationErrors));
            this.RaisePropertyChanged(nameof(IsInvalid));
            this.RaisePropertyChanged(nameof(ShowHiddenBadge));
            RaiseStatusChanged();
            this.RaisePropertyChanged(nameof(HasNodeDiagnostics));
        }

        /// <summary>添加分级</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddLevelCommand { get; }

        /// <summary>
        /// 悬浮属性卡片中“打开编辑页”按钮的命令：与双击同行为——转交宿主 VM 的 <see cref="GraphEditorViewModel.RequestedNodeEditor"/> 回调。
        /// <para>之所以在节点 VM 上直接建一个命令，而不用 <c>RelativeSource AncestorType=ItemsControl</c> 取宿主命令：
        /// Popup 内容在独立的可视树里，FindAncestor 到 PopupRoot 就止步，无法穿过它回到主树；
        /// 将命令下行到节点 VM 上后，XAML 只需（在当前节点 VM 的 DataContext 上）直接 <c>{Binding OpenEditorCommand}</c> 即可。</para>
        /// </summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenEditorCommand { get; }

        /// <summary>删除分级行</summary>
        public ReactiveCommand<LevelRuleViewModel, RxVoid> RemoveLevelCommand { get; }

        /// <summary>添加通用参数行</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddGenericParameterCommand { get; }

        /// <summary>删除通用参数行</summary>
        public ReactiveCommand<GenericParameterItemViewModel, RxVoid> RemoveGenericParameterCommand { get; }

        /// <summary>工具未登记参数目录（编辑器回退通用键值编辑）</summary>
        public bool IsUnregisteredTool { get; private set; }

        /// <summary>已登记且存在可编辑参数项</summary>
        public bool HasParameterItems { get; private set; }

        /// <summary>已登记但无参数项（显示"无可编辑参数"提示）</summary>
        public bool HasNoParameterItems => !IsUnregisteredTool && ParameterItems.Count == 0;

        #endregion

        #region 校正状态

        /// <summary>自动校正固化参数键集合（非 Auto 方式时统一清除）</summary>
        private static readonly string[] CorrectionParameterKeys =
        [
            CorrectionAutoFit.ModeKey, CorrectionAutoFit.KKey, CorrectionAutoFit.BKey,
            CorrectionAutoFit.XModeKey, CorrectionAutoFit.XKKey, CorrectionAutoFit.XBKey,
            CorrectionAutoFit.YModeKey, CorrectionAutoFit.YKKey, CorrectionAutoFit.YBKey,
            CorrectionAutoFit.DateKey
        ];

        /// <summary>是否数据校正节点（属性面板显示校正状态区/画布过期高亮）</summary>
        public bool IsCorrectionNode => Node.Kind == NodeKind.Correction;

        private string _correctionResultText = string.Empty;
        /// <summary>已固化的自动校正结果摘要（如 "Linear: K=1.0021, B=-0.35"；空=无）</summary>
        public string CorrectionResultText
        {
            get => _correctionResultText;
            private set
            {
                this.RaiseAndSetIfChanged(ref _correctionResultText, value);
                this.RaisePropertyChanged(nameof(HasCorrectionResult));
            }
        }

        /// <summary>是否存在已固化的自动校正结果</summary>
        public bool HasCorrectionResult => _correctionResultText.Length > 0;

        private string _correctionError = string.Empty;
        /// <summary>自动校正拟合错误提示（空串=无错误）</summary>
        public string CorrectionErrorText
        {
            get => _correctionError;
            private set
            {
                this.RaiseAndSetIfChanged(ref _correctionError, value);
                this.RaisePropertyChanged(nameof(HasCorrectionError));
            }
        }

        /// <summary>存在自动校正拟合错误</summary>
        public bool HasCorrectionError => _correctionError.Length > 0;

        /// <summary>校正日期文本（已记录时显示日期，未校正显示占位文案）</summary>
        public string CorrectionDateText
        {
            get
            {
                string raw = ReadRawText(CorrectionAutoFit.DateKey);
                return raw.Length > 0 ? raw : LanguageManager.Instance["ARC_CorrectionNoDate"];
            }
        }

        /// <summary>是否超过校正有效期（已记录日期且距今天数超过全局有效期天数）</summary>
        public bool IsCorrectionExpired
        {
            get
            {
                if (!TryGetCorrectionDate(out DateTime date))
                {
                    return false;
                }

                int validDays = ConfigManager.Instance.Get<SoftwareSettings>().CorrectionValidDays;
                return validDays > 0 && (DateTime.Now - date).TotalDays > validDays;
            }
        }

        /// <summary>校正过期提示文本（未过期为空）</summary>
        public string CorrectionExpiredText
        {
            get
            {
                if (!IsCorrectionExpired)
                {
                    return string.Empty;
                }

                int validDays = ConfigManager.Instance.Get<SoftwareSettings>().CorrectionValidDays;
                return string.Format(LanguageManager.Instance["ARC_CorrectionExpired"], validDays);
            }
        }

        #endregion

        #region 候选

        private IReadOnlyList<string> _inputRefCandidates = [];
        /// <summary>直接上游节点名候选（步骤引用/变量映射下拉；由编辑器刷新）</summary>
        public IReadOnlyList<string> InputRefCandidates
        {
            get => _inputRefCandidates;
            private set => this.RaiseAndSetIfChanged(ref _inputRefCandidates, value);
        }

        /// <summary>上游输入摘要（节点编辑窗口头部只读展示；连线/改名后随 RefreshCandidates 刷新）</summary>
        public string UpstreamSummaryText => InputRefCandidates.Count > 0
            ? string.Join(", ", InputRefCandidates)
            : LanguageManager.Instance["ARC_NodeNoUpstream"];

        /// <summary>是否支持手动调整上游输入顺序（当前仅曲线合并：合并顺序=context.Inputs=InputIds 顺序）</summary>
        public bool SupportsInputReorder => Node.ToolId == "Curve.Merge";

        private readonly ObservableCollection<UpstreamOrderRowViewModel> _upstreamOrderRows = [];
        /// <summary>
        /// 上游输入顺序行（仅 SupportsInputReorder 时填充）。集合实例稳定：拖动期间按行实例原地 Move，
        /// 只有连线/改名才整体重建 —— 拖拽行为按数据项跟踪行容器，换掉实例会让被拖行“消失”。
        /// </summary>
        public ObservableCollection<UpstreamOrderRowViewModel> UpstreamOrderRows => _upstreamOrderRows;

        /// <summary>是否显示上游顺序调整区（曲线合并且有 ≥2 上游时才有意义）</summary>
        public bool ShowInputReorder => SupportsInputReorder && Node.InputIds.Count > 1;

        /// <summary>上游顺序拖拽排序命令（SortableListBehavior 的出口：行为不改集合，只把「谁移到第几位」交回这里）</summary>
        public ReactiveCommand<SortableListReorderRequest, RxVoid> ReorderUpstreamCommand { get; }

        /// <summary>重建上游顺序行（按当前 InputIds 顺序；连线增删/上游改名后由 RefreshCandidates 调用）</summary>
        private void RebuildUpstreamOrderRows()
        {
            _upstreamOrderRows.Clear();
            int count = Node.InputIds.Count;
            for (int i = 0; i < count; i++)
            {
                string inputId = Node.InputIds[i];
                string display = _owner.GetNode(inputId)?.Name ?? inputId;
                _upstreamOrderRows.Add(new UpstreamOrderRowViewModel(display, i + 1));
            }
            this.RaisePropertyChanged(nameof(ShowInputReorder));
        }

        /// <summary>
        /// 上游顺序拖拽排序：拖动中实时换位（每次跨行一条 Moving），整段拖动折算一步历史。
        /// 「一步」的口径与输出项拖拽排序一致：首条 Moving 拍快照，收尾（Completed）才入栈，Esc 取消则作废。
        /// </summary>
        private void ReorderUpstream(SortableListReorderRequest request)
        {
            if (request.Item is not UpstreamOrderRowViewModel dragged)
            {
                return;
            }

            switch (request.Phase)
            {
                case SortableListReorderPhase.Cancelled:
                    // 取消：先作废快照（本次拖拽不留历史），再按请求下标（行为已置为起始位）移回
                    _owner.CancelInputOrderGesture();
                    MoveUpstreamRow(dragged, request.NewIndex);
                    return;

                case SortableListReorderPhase.Completed:
                    _owner.CommitInputOrderGesture(Node);
                    return;

                default:
                    // 首条实时重排才拍「拖动前」快照（必须早于本次换位），后续重排共用同一份
                    _owner.BeginInputOrderGesture();
                    MoveUpstreamRow(dragged, request.NewIndex);
                    return;
            }
        }

        /// <summary>
        /// 把某行移到目标下标：模型 InputIds 与行集合同步换位，再按新顺序重编号。
        /// 拖动期间不刷新候选/校验（那些会重建行容器，顿挫会盖掉让位补间），由收尾统一处理。
        /// </summary>
        private void MoveUpstreamRow(UpstreamOrderRowViewModel dragged, int targetIndex)
        {
            int from = _upstreamOrderRows.IndexOf(dragged);
            if (from < 0 || _upstreamOrderRows.Count == 0)
            {
                return;
            }

            int to = Math.Clamp(targetIndex, 0, _upstreamOrderRows.Count - 1);
            if (from == to)
            {
                return;
            }

            _owner.ApplyInputMove(Node, from, to);
            _upstreamOrderRows.Move(from, to);
            RenumberUpstreamRows();
        }

        /// <summary>按集合当前顺序重写序号（1 基；行实例不换，只改序号属性）</summary>
        private void RenumberUpstreamRows()
        {
            for (int i = 0; i < _upstreamOrderRows.Count; i++)
            {
                _upstreamOrderRows[i].Order = i + 1;
            }
        }

        #endregion

        /// <summary>
        /// 创建节点 VM（从既有节点定义装载编辑态）。
        /// </summary>
        public GraphNodeViewModel(GraphEditorViewModel owner, GraphNode node)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            Node = node ?? throw new ArgumentNullException(nameof(node));

            // 数据源键候选随模块声明动态化（共享图编辑器不认识具体数据源）
            _inputKeyCandidates = owner.SourceInputKeys;

            _name = node.Name;
            _editorX = node.EditorX;
            _editorY = node.EditorY;
            _judgeRangeText = node.JudgeRange ?? string.Empty;
            _judgeRangeYText = node.JudgeRangeY ?? string.Empty;

            AddLevelCommand = ReactiveCommand.Create(AddLevel);
            OpenEditorCommand = ReactiveCommand.Create(() =>
            {
                // 保持与双击同路径：宿主 VM 把命令转给 View 侧代码接线（OpenNodeEditor 弹窗），
                // 如宿主尚未接线（未接入视图）则默默呼敭，不报异常。
                _owner.RequestedNodeEditor?.Invoke(this);
            });
            RemoveLevelCommand = ReactiveCommand.Create<LevelRuleViewModel>(RemoveLevel);
            AddGenericParameterCommand = ReactiveCommand.Create(AddGenericParameter);
            RemoveGenericParameterCommand = ReactiveCommand.Create<GenericParameterItemViewModel>(RemoveGenericParameter);
            ReorderUpstreamCommand = ReactiveCommand.Create<SortableListReorderRequest>(ReorderUpstream);
            OpenJudgeRangeEditorCommand = ReactiveCommand.Create(OpenJudgeRangeEditor);
            OpenJudgeRangeYEditorCommand = ReactiveCommand.Create(OpenJudgeRangeYEditor);
            GenerateEnvelopeFromStandardCommand = ReactiveCommand.Create(GenerateEnvelopeFromStandard);

            foreach (LevelRule rule in node.Levels)
            {
                Levels.Add(new LevelRuleViewModel(this, rule));
            }
            ApplyLevelSortNumbers();

            RebuildParameterItems();
            RefreshParameterVisibility();
            RefreshCorrectionState(parametersChanged: false);
            RefreshCandidates();
            RevalidateNodeName();
            JudgeRangeError = IsRangeTextValid(_judgeRangeText)
                ? string.Empty
                : LanguageManager.Instance["ARC_JudgeRangeInvalid"];
            JudgeRangeYError = IsRangeTextValid(_judgeRangeYText)
                ? string.Empty
                : LanguageManager.Instance["ARC_JudgeRangeInvalid"];
        }

        /// <summary>打开 X 判定范围可视化编辑器（确定后走 JudgeRangeText setter）</summary>
        private void OpenJudgeRangeEditor()
        {
            string? edited = RangeEditorLauncher.Edit(JudgeRangeText);
            if (edited is not null)
            {
                JudgeRangeText = edited;
            }
        }

        /// <summary>打开 Y 判定范围可视化编辑器（确定后走 JudgeRangeYText setter）</summary>
        private void OpenJudgeRangeYEditor()
        {
            string? edited = RangeEditorLauncher.Edit(JudgeRangeYText);
            if (edited is not null)
            {
                JudgeRangeYText = edited;
            }
        }

        #region 候选与校验

        private string SourceSubtitle()
        {
            // 显示名取自编辑器注入的模块数据源候选（按键匹配），未命中回退键原值
            string key = Node.InputKey ?? string.Empty;
            return _owner.SourceInputKeys.FirstOrDefault(o => o.Value == key)?.Display ?? key;
        }

        /// <summary>重算上游候选（连线增删/上游改名后由编辑器调用）</summary>
        public void RefreshCandidates()
        {
            List<string> upstreamNames = [];
            foreach (string inputId in Node.InputIds)
            {
                GraphNodeViewModel? upstream = _owner.GetNode(inputId);
                if (upstream is not null && upstream.Name.Length > 0)
                {
                    upstreamNames.Add(upstream.Name);
                }
            }

            // 内容未变则不换集合实例、不发通知：步骤引用/变量映射下拉的 ItemsSource 一旦被整体替换，
            // Selector 会在重置过程中把 SelectedItem 置空并经 TwoWay 回写清空 Step（表现为候选能显示却选不中）
            bool candidatesChanged = !InputRefCandidates.SequenceEqual(upstreamNames);
            if (candidatesChanged)
            {
                InputRefCandidates = upstreamNames;
                this.RaisePropertyChanged(nameof(UpstreamSummaryText));
            }

            // 参数项（步骤引用/变量映射行下拉）候选刷新 + 变量行上游类型徽章刷新
            foreach (ToolParameterItemViewModel item in ParameterItems)
            {
                if (candidatesChanged)
                {
                    item.RaiseStepRefCandidatesChanged();
                }
                item.RefreshVariableUpstreamKinds();
            }

            // 输出类型显示与输出节点首个上游类型（随图结构变化）
            if (Node.Kind == NodeKind.Output)
            {
                RefreshUpstreamKind();
            }
            this.RaisePropertyChanged(nameof(OutputKindDisplayText));

            // 曲线合并：上游顺序可编辑，随 InputIds 当前顺序重建顺序行（集合原地更新，不换实例）
            if (SupportsInputReorder)
            {
                RebuildUpstreamOrderRows();
            }
        }

        /// <summary>重校验节点名（空值 / 同类型内唯一；不同类型可同名）</summary>
        internal void RevalidateNodeName()
        {
            string error = string.Empty;
            if (string.IsNullOrWhiteSpace(_name))
            {
                error = LanguageManager.Instance["ARC_StepNameEmpty"];
            }
            else if (_owner.IsNodeNameDuplicate(this, _name))
            {
                error = LanguageManager.Instance["ARC_StepNameDuplicate"];
            }
            NodeNameError = error;
        }

        /// <summary>
        /// 判定范围文本即时校验：空串合法（不判定）；
        /// 每段交给 <see cref="RangeCollection.TryParseSegment"/> 判定——与运行时同一口径，
        /// 因此 "[低,高]"、"(低,高)"、混合边界 "[低,高)" / "(低,高]" 和无括号 "低,高" 全部合法。
        /// 早先只接受「两端括号同型」，导致范围编辑器产出的混合边界被误判为格式错误。
        /// </summary>
        public static bool IsRangeTextValid(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!RangeCollection.TryParseSegment(part, out _))
                {
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region 私有操作

        /// <summary>按当前 ToolId 的参数目录重建编辑项（未登记时回退通用键值行）</summary>
        private void RebuildParameterItems()
        {
            ParameterItems.Clear();
            GenericParameterItems.Clear();

            string toolId = Node.ToolId ?? string.Empty;
            IReadOnlyList<ToolParameterDescriptor> descriptors = ToolParameterCatalog.GetParameters(toolId);
            IsUnregisteredTool = HasToolSlot && descriptors.Count == 0;

            if (IsUnregisteredTool)
            {
                // 未登记工具：现有 Parameters 全部以键值行显示
                foreach (KeyValuePair<string, object?> pair in Node.Parameters)
                {
                    GenericParameterItems.Add(new GenericParameterItemViewModel(
                        this, pair.Key, pair.Value?.ToString() ?? string.Empty));
                }
            }
            else
            {
                foreach (ToolParameterDescriptor descriptor in descriptors)
                {
                    ParameterItems.Add(new ToolParameterItemViewModel(this, descriptor));
                }
            }

            HasParameterItems = ParameterItems.Count > 0;
            this.RaisePropertyChanged(nameof(IsUnregisteredTool));
            this.RaisePropertyChanged(nameof(HasParameterItems));
            this.RaisePropertyChanged(nameof(HasNoParameterItems));
        }

        /// <summary>
        /// 刷新跨参数联动告警（当前仅 Butterworth 奈奎斯特校验）：
        /// 一个参数项写值时，需让同一工具的其他参数项重算依赖它们的提示。
        /// </summary>
        internal void RefreshToolCrossChecks()
        {
            for (int i = 0; i < ParameterItems.Count; i++)
            {
                ParameterItems[i].RefreshCrossCheck();
            }
        }

        private void AddLevel()
        {
            LevelRule rule = new()
            {
                LevelName = $"L{Levels.Count + 1}",
                JudgeRange = string.Empty,
                Color = "#2ECC71",
                SortNumber = Levels.Count
            };
            Node.Levels.Add(rule);
            Levels.Add(new LevelRuleViewModel(this, rule));
            this.RaisePropertyChanged(nameof(HasLevels));
            this.RaisePropertyChanged(nameof(LevelSummaryText));
            NotifyDirty();
        }

        internal void RemoveLevel(LevelRuleViewModel item)
        {
            if (item is null)
            {
                return;
            }
            Levels.Remove(item);
            Node.Levels.Remove(item.Rule);
            ApplyLevelSortNumbers();
            this.RaisePropertyChanged(nameof(HasLevels));
            this.RaisePropertyChanged(nameof(LevelSummaryText));
            NotifyDirty();
        }

        /// <summary>分级 SortNumber 由集合索引维护</summary>
        private void ApplyLevelSortNumbers()
        {
            for (int i = 0; i < Levels.Count; i++)
            {
                Levels[i].Rule.SortNumber = i;
            }
        }

        private void AddGenericParameter()
        {
            string key = "param1";
            int suffix = 2;
            while (Node.Parameters.ContainsKey(key))
            {
                key = $"param{suffix}";
                suffix++;
            }
            Node.Parameters[key] = string.Empty;
            GenericParameterItems.Add(new GenericParameterItemViewModel(this, key, string.Empty));
            NotifyDirty();
        }

        private void RemoveGenericParameter(GenericParameterItemViewModel? item)
        {
            if (item is null)
            {
                return;
            }
            Node.Parameters.Remove(item.Key);
            GenericParameterItems.Remove(item);
            NotifyDirty();
        }

        /// <summary>脏状态透传（编辑器统一通知父 VM）</summary>
        internal void NotifyDirty()
        {
            _owner.NotifyDirty();
        }

        /// <summary>参数变更透传（刷新显隐联动与校正状态；参数可能改变动态输出类型/约束：重推断 + 重校验）</summary>
        internal void NotifyParametersChanged()
        {
            RefreshParameterVisibility();
            RefreshCorrectionState(parametersChanged: true);
            // 曲线输出行的颜色/勾选直读参数项，参数在任一处变更后本段绑定需同步重取
            _curveOutputColorOptions = null;
            this.RaisePropertyChanged(nameof(CurveOutputColor));
            this.RaisePropertyChanged(nameof(CurveOutputColorBrush));
            this.RaisePropertyChanged(nameof(CurveOutputColorOptions));
            this.RaisePropertyChanged(nameof(CurveOutputShowOnChart));
            // 包络开关同样直读参数项：任一处（编辑页参数区 / 节点编辑大页 / 撤销）改了 showEnvelope
            // 都必须重通知，否则预览页悬浮卡的开关会停在旧状态
            this.RaisePropertyChanged(nameof(CurveOutputShowEnvelope));
            // judgeMode 等参数变化影响 StandardCurve 块可见性（曲线输出节点才重算）
            this.RaisePropertyChanged(nameof(ShowStandardCurveBlock));
            _owner.NotifyGraphSemanticsChanged();
        }

        /// <summary>刷新全部参数项可见性（显隐联动）</summary>
        private void RefreshParameterVisibility()
        {
            foreach (ToolParameterItemViewModel item in ParameterItems)
            {
                item.RefreshVisibility();
            }

            // 曲线输出的「显示到界面」已由顶部「隐藏显示」开关统一承载（见 HideDisplay），
            // 这里抑制该参数行，避免编辑页参数区与卡片摘要出现重复入口
            if (IsPostOutput)
            {
                foreach (ToolParameterItemViewModel item in ParameterItems)
                {
                    if (string.Equals(item.Descriptor.Key, ShowOnChartParameterKey, StringComparison.Ordinal))
                    {
                        item.IsVisible = false;
                    }
                }
            }
        }

        /// <summary>
        /// 刷新自动校正状态：按当前参数拟合并固化校正方式/参数与校正日期；
        /// 拟合失败时保留既有固化参数与日期并展示错误；非 Auto 方式清除固化与日期。
        /// parametersChanged=true 表示由用户参数变更触发（拟合成功时刷新校正日期）。
        /// </summary>
        private void RefreshCorrectionState(bool parametersChanged)
        {
            if (!IsCorrectionNode)
            {
                return;
            }

            bool anyAuto = false;
            bool fitted = false;
            string? error = null;

            switch (Node.ToolId)
            {
                case "Correct.Value":
                    anyAuto = IsAutoModeText(ReadParameterText("mode"));
                    if (anyAuto)
                    {
                        fitted = CorrectionAutoFit.TryFitValue(
                            ReadParameterText("measurements"), ReadParameterText("targets"),
                            out (string Mode, double K, double B) valueFit, out error);
                        if (fitted)
                        {
                            Node.Parameters[CorrectionAutoFit.ModeKey] = valueFit.Mode;
                            Node.Parameters[CorrectionAutoFit.KKey] = valueFit.K;
                            Node.Parameters[CorrectionAutoFit.BKey] = valueFit.B;
                        }
                    }
                    break;

                case "Correct.Point":
                    string xMode = ReadParameterText("xMode");
                    string yMode = ReadParameterText("yMode");
                    bool xAuto = IsAutoModeText(xMode);
                    bool yAuto = IsAutoModeText(yMode);
                    anyAuto = xAuto || yAuto;
                    if (anyAuto)
                    {
                        fitted = CorrectionAutoFit.TryFitPoint(
                            ReadParameterText("measurePoints"), ReadParameterText("targetPoints"),
                            out (string XMode, double XK, double XB, string YMode, double YK, double YB) pointFit, out error);
                        if (fitted)
                        {
                            // 仅固化 Auto 轴结果（手动轴继续使用手动参数）
                            if (xAuto)
                            {
                                Node.Parameters[CorrectionAutoFit.XModeKey] = pointFit.XMode;
                                Node.Parameters[CorrectionAutoFit.XKKey] = pointFit.XK;
                                Node.Parameters[CorrectionAutoFit.XBKey] = pointFit.XB;
                            }
                            if (yAuto)
                            {
                                Node.Parameters[CorrectionAutoFit.YModeKey] = pointFit.YMode;
                                Node.Parameters[CorrectionAutoFit.YKKey] = pointFit.YK;
                                Node.Parameters[CorrectionAutoFit.YBKey] = pointFit.YB;
                            }
                        }
                    }
                    break;

                case "Correct.Curve":
                    bool curveXAuto = IsAutoModeText(ReadParameterText("xMode"));
                    bool curveYAuto = IsAutoModeText(ReadParameterText("mode"));
                    anyAuto = curveXAuto || curveYAuto;
                    if (anyAuto)
                    {
                        // X/Y 分轴拟合、分轴固化：某一轴缺参数不影响另一轴已拟合成功的结果，错误按轴拼接后展示
                        fitted = true;
                        List<string>? curveErrors = null;

                        if (curveXAuto)
                        {
                            // X 轴与 Y 轴同口径：读目标/实测曲线文件，按索引配对 X 后拟合（两轴互相独立）
                            if (CorrectionAutoFit.TryFitCurveX(
                                    ReadParameterText("xMeasureFiles"), ReadParameterText("xTargetFile"),
                                    out (string Mode, double K, double B) curveXFit, out string? curveXError))
                            {
                                Node.Parameters[CorrectionAutoFit.XModeKey] = curveXFit.Mode;
                                Node.Parameters[CorrectionAutoFit.XKKey] = curveXFit.K;
                                Node.Parameters[CorrectionAutoFit.XBKey] = curveXFit.B;
                            }
                            else
                            {
                                fitted = false;
                                curveErrors = [curveXError ?? string.Empty];
                            }
                        }

                        if (curveYAuto)
                        {
                            if (CorrectionAutoFit.TryFitCurve(
                                    ReadParameterText("measureFiles"), ReadParameterText("targetFile"),
                                    out (string Mode, double K, double B) curveFit, out string? curveError))
                            {
                                Node.Parameters[CorrectionAutoFit.ModeKey] = curveFit.Mode;
                                Node.Parameters[CorrectionAutoFit.KKey] = curveFit.K;
                                Node.Parameters[CorrectionAutoFit.BKey] = curveFit.B;
                            }
                            else
                            {
                                fitted = false;
                                (curveErrors ??= []).Add(curveError ?? string.Empty);
                            }
                        }

                        error = curveErrors is { Count: > 0 } ? string.Join("；", curveErrors) : null;
                    }
                    break;

                default:
                    break;
            }

            if (anyAuto && fitted)
            {
                // 拟合成功：用户参数变更时刷新校正日期；装载时日期缺失则补齐（旧档案）
                if (parametersChanged || ReadRawText(CorrectionAutoFit.DateKey).Length == 0)
                {
                    Node.Parameters[CorrectionAutoFit.DateKey] =
                        DateTime.Now.ToString(CorrectionAutoFit.DateFormat, CultureInfo.InvariantCulture);
                }
                CorrectionErrorText = string.Empty;
            }
            else if (anyAuto)
            {
                // 拟合失败：保留既有固化参数与日期，仅展示错误提示（修复输入后自动恢复）
                CorrectionErrorText = error ?? string.Empty;
            }
            else
            {
                // 非 Auto 方式：移除固化参数与校正日期（残留键不再参与运行时）
                foreach (string key in CorrectionParameterKeys)
                {
                    Node.Parameters.Remove(key);
                }
                CorrectionErrorText = string.Empty;
            }

            CorrectionResultText = BuildCorrectionResultText();
            this.RaisePropertyChanged(nameof(CorrectionDateText));
            this.RaisePropertyChanged(nameof(IsCorrectionExpired));
            this.RaisePropertyChanged(nameof(CorrectionExpiredText));
        }

        /// <summary>构建自动校正结果摘要文本（从固化参数读取；无固化返回空串）</summary>
        private string BuildCorrectionResultText()
        {
            if (Node.ToolId == "Correct.Value")
            {
                string mode = ReadRawText(CorrectionAutoFit.ModeKey);
                return mode.Length > 0
                    ? $"{mode}: K={ReadRawDouble(CorrectionAutoFit.KKey):0.####}, B={ReadRawDouble(CorrectionAutoFit.BKey):0.####}"
                    : string.Empty;
            }

            if (Node.ToolId == "Correct.Curve")
            {
                // 曲线：X 固化在 resolvedX*、Y 固化沿用值校正的 resolved*（两轴可只固一侧）
                string xMode = ReadRawText(CorrectionAutoFit.XModeKey);
                string yMode = ReadRawText(CorrectionAutoFit.ModeKey);
                string xText = xMode.Length > 0
                    ? $"X: {xMode} K={ReadRawDouble(CorrectionAutoFit.XKKey):0.####}, B={ReadRawDouble(CorrectionAutoFit.XBKey):0.####}"
                    : string.Empty;
                string yText = yMode.Length > 0
                    ? $"Y: {yMode} K={ReadRawDouble(CorrectionAutoFit.KKey):0.####}, B={ReadRawDouble(CorrectionAutoFit.BKey):0.####}"
                    : string.Empty;
                return JoinAxisText(xText, yText);
            }

            if (Node.ToolId == "Correct.Point")
            {
                string xMode = ReadRawText(CorrectionAutoFit.XModeKey);
                string yMode = ReadRawText(CorrectionAutoFit.YModeKey);
                string xText = xMode.Length > 0
                    ? $"X: {xMode} K={ReadRawDouble(CorrectionAutoFit.XKKey):0.####}, B={ReadRawDouble(CorrectionAutoFit.XBKey):0.####}"
                    : string.Empty;
                string yText = yMode.Length > 0
                    ? $"Y: {yMode} K={ReadRawDouble(CorrectionAutoFit.YKKey):0.####}, B={ReadRawDouble(CorrectionAutoFit.YBKey):0.####}"
                    : string.Empty;
                return JoinAxisText(xText, yText);
            }

            return string.Empty;
        }

        /// <summary>按轴拼接校正摘要：两轴都有时换行，只有一轴时原样返回</summary>
        private static string JoinAxisText(string xText, string yText) =>
            xText.Length > 0 && yText.Length > 0 ? $"{xText}\n{yText}" : xText + yText;

        /// <summary>按参数键读取编辑项当前文本（含默认值回退；键不存在返回空串）</summary>
        private string ReadParameterText(string key)
        {
            foreach (ToolParameterItemViewModel item in ParameterItems)
            {
                if (string.Equals(item.Descriptor.Key, key, StringComparison.Ordinal))
                {
                    return item.ReadAsString();
                }
            }
            return string.Empty;
        }

        /// <summary>读取节点原始参数文本（不含默认值回退；键不存在返回空串）</summary>
        private string ReadRawText(string key) =>
            Node.Parameters.TryGetValue(key, out object? value) && value is not null
                ? value.ToString() ?? string.Empty
                : string.Empty;

        /// <summary>读取节点原始参数数值（不变量解析；缺失/非法返回 0）</summary>
        private double ReadRawDouble(string key) =>
            double.TryParse(ReadRawText(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                ? parsed
                : 0.0;

        #region 曲线输出包络（StandardCurve 生成）

        /// <summary>是否曲线输出节点（StandardCurve 生成入口显示依据）</summary>
        public bool IsCurveDisplayNode => Node.ToolId == "Output.CurveDisplay";

        /// <summary>曲线输出节点且判定模式为 StandardCurve（显示标样生成块）</summary>
        public bool ShowStandardCurveBlock =>
            IsCurveDisplayNode
            && string.Equals(ReadRawText("judgeMode"), nameof(EnvelopeMode.StandardCurve), StringComparison.OrdinalIgnoreCase);

        /// <summary>按标样曲线生成上下限点集包络并写回参数（存盘由档案序列化承担）</summary>
        public ReactiveCommand<RxVoid, RxVoid> GenerateEnvelopeFromStandardCommand { get; }

        private void GenerateEnvelopeFromStandard()
        {
            string path = ReadRawText("standardCurveFile");
            if (!CurveFileIO.TryReadCurve(path, out CurveData? standard, out string? readError) || standard is null)
            {
                ShowEnvelopePrompt(string.IsNullOrEmpty(readError)
                    ? LanguageManager.Instance["ENV_NoStdData"]
                    : readError);
                return;
            }

            IReadOnlyList<RangeSegment> segments = RangeCollection.Parse(ReadRawText("detectionRange")).Segments;
            EnvelopeLimitMode limitMode =
                Enum.TryParse(ReadRawText("stdLimitMode"), ignoreCase: true, out EnvelopeLimitMode parsed)
                    ? parsed
                    : EnvelopeLimitMode.Offset;
            double upperValue = ReadRawDouble("stdUpperValue");
            double lowerValue = ReadRawDouble("stdLowerValue");

            if (!CurveMath.TryBuildStandardEnvelope(standard, segments, limitMode, upperValue, lowerValue,
                    out (double X, double Y)[] upper, out (double X, double Y)[] lower, out string? buildError))
            {
                ShowEnvelopePrompt(string.IsNullOrEmpty(buildError)
                    ? LanguageManager.Instance["ENV_NoStdData"]
                    : buildError);
                return;
            }

            // 写回点集参数（InvariantCulture，";" 分点、"," 分 xy，与运行时 Points 解析一致）
            Node.Parameters["upperPoints"] = FormatEnvelopePoints(upper);
            Node.Parameters["lowerPoints"] = FormatEnvelopePoints(lower);
            RebuildParameterItems();
            RefreshParameterVisibility();
            NotifyDirty();

            // 百分比模式遇标样含 0/负值时上下限可能反转，提示但不阻断（判定语义仍按带处理）；
            // 包络可视化统一在测试预览页查看，这里只反馈写入结果
            bool crossed = limitMode == EnvelopeLimitMode.Percent && HasCrossing(upper, lower);
            if (crossed)
            {
                ShowEnvelopePrompt(LanguageManager.Instance["ENV_PercentCrossHint"]);
            }
            else
            {
                ShowEnvelopeInfo(string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_EnvelopePointsWritten"],
                    upper.Length.ToString(CultureInfo.CurrentCulture)));
            }
        }

        /// <summary>点集→存盘串（与 CommitListItems/ImportPoints 同格式："x,y" 用 ";" 连接，不变量文化）。</summary>
        private static string FormatEnvelopePoints((double X, double Y)[] points)
        {
            string[] parts = new string[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                parts[i] = points[i].X.ToString("R", CultureInfo.InvariantCulture) + ","
                    + points[i].Y.ToString("R", CultureInfo.InvariantCulture);
            }

            return string.Join(";", parts);
        }

        /// <summary>是否存在上限点低于下限点（百分比反转）。</summary>
        private static bool HasCrossing((double X, double Y)[] upper, (double X, double Y)[] lower)
        {
            int n = Math.Min(upper.Length, lower.Length);
            for (int i = 0; i < n; i++)
            {
                if (upper[i].Y < lower[i].Y)
                {
                    return true;
                }
            }

            return false;
        }

        private static void ShowEnvelopePrompt(string message)
        {
            AppFramework.UI.Controls.AntMessageBox.Show(message,
                LanguageManager.Instance["MW_PromptText"],
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }

        private static void ShowEnvelopeInfo(string message)
        {
            AppFramework.UI.Controls.AntMessageBox.Show(message,
                LanguageManager.Instance["MW_PromptText"],
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }

        #endregion

        /// <summary>是否 Auto 校正方式（忽略大小写）</summary>
        private static bool IsAutoModeText(string mode) =>
            string.Equals(mode, "Auto", StringComparison.OrdinalIgnoreCase);

        /// <summary>解析校正日期（格式 yyyy-MM-dd HH:mm）</summary>
        private bool TryGetCorrectionDate(out DateTime date) =>
            DateTime.TryParseExact(ReadRawText(CorrectionAutoFit.DateKey),
                CorrectionAutoFit.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

        #endregion
    }
}
