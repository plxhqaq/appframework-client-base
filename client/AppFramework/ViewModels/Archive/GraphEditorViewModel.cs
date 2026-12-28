using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Legacy;
using AppFramework.Data.Processing.Models;
using AppFramework.Model.Archive;
using AppFramework.Module;
using AppFramework.Service.Profile.Serialization;
using AppFramework.UI.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 数据链图编辑器 ViewModel：维护档案副本内的
    /// <see cref="ProcessingGraphDefinition"/>（DAG：数据源→输入适配器→算法→输出）。
    /// 节点集合与连线集合（由 InputIds 派生维护）；连线经分区规则校验；
    /// 实时调用 <see cref="GraphValidator"/> 显示错误列表；画布交互事件由 View CodeBehind 转发命令。
    /// </summary>
    public class GraphEditorViewModel : ViewModelBase
    {
        private readonly IDataProcessingToolRegistry _toolRegistry;
        private readonly Action _notifyDirty;

        /// <summary>编辑中的图定义（档案副本内对象，直接引用安全）</summary>
        public ProcessingGraphDefinition Graph { get; }

        /// <summary>节点集合（画布 ItemsControl 绑定）</summary>
        public ObservableCollection<GraphNodeViewModel> Nodes { get; } = [];

        /// <summary>连线集合（由节点 InputIds 派生维护）</summary>
        public ObservableCollection<GraphConnectionViewModel> Connections { get; } = [];

        #region 选中态

        private GraphNodeViewModel? _selectedNode;
        /// <summary>当前选中的节点（属性面板绑定）</summary>
        public GraphNodeViewModel? SelectedNode
        {
            get => _selectedNode;
            set
            {
                if (ReferenceEquals(_selectedNode, value))
                {
                    return;
                }

                if (_selectedNode is not null)
                {
                    _selectedNode.IsSelected = false;
                }
                _selectedNode = value;
                if (_selectedNode is not null)
                {
                    _selectedNode.IsSelected = true;
                }
                this.RaisePropertyChanged(nameof(SelectedNode));
                this.RaisePropertyChanged(nameof(HasNoSelection));
                this.RaisePropertyChanged(nameof(HasSelection));
                // 选中只驱动悬浮卡，不驱动聚焦：聚焦锚点由 F 键/工具栏按钮显式指定
                this.RaisePropertyChanged(nameof(CanFocusSelection));
            }
        }

        private GraphConnectionViewModel? _selectedConnection;
        /// <summary>当前选中的连线（Delete 键删除）</summary>
        public GraphConnectionViewModel? SelectedConnection
        {
            get => _selectedConnection;
            set
            {
                if (ReferenceEquals(_selectedConnection, value))
                {
                    return;
                }

                // 聚焦中拒绝选中链外连线：淡化只是降噪，并不等于“禁用”，但用户点错一条再按 Delete 就会删错连线
                // （链外连线在视图侧已不可命中，这里是第二道闸：仍被代码/快捷键选中时不生效）
                if (value is not null && IsFocusMode && !value.IsFocusChain)
                {
                    return;
                }

                if (_selectedConnection is not null)
                {
                    _selectedConnection.IsSelected = false;
                }
                _selectedConnection = value;
                if (_selectedConnection is not null)
                {
                    _selectedConnection.IsSelected = true;
                }
                this.RaisePropertyChanged(nameof(SelectedConnection));
            }
        }

        /// <summary>未选中节点提示</summary>
        public bool HasNoSelection => SelectedNode is null;

        #endregion

        #region 链路聚焦（淡化无关元素，锚点独立于选中）

        private bool _isFocusMode;
        /// <summary>
        /// 聚焦模式：锁定一个锚点节点，画布上不属于其链路（全部祖先 ↔ 锚点 ↔ 全部后代）的元素淡化。
        /// 与「选中」解耦：选中只决定悬浮卡显示谁，锚点由 F 键／工具栏按钮显式切换，
        /// 因此聚焦后点别的节点看详情不会把已聚焦的链路弄丢。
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
                // 同 IsFocusDimmed：返回的是新值而非“是否变化”，退出聚焦（false）时不能靠 if 包住派生通知
                this.RaisePropertyChanged(nameof(HasFocusNode));
                this.RaisePropertyChanged(nameof(CanFocusSelection));
            }
        }

        private string? _focusNodeId;
        /// <summary>聚焦锚点节点 Id（只存 Id：撤销/重载会重建节点 VM，存实例会指向废对象）</summary>
        public string? FocusNodeId
        {
            get => _focusNodeId;
            private set
            {
                // 字符串字段不用 RaiseAndSetIfChanged：它对 string 返回新值而不是 bool，判不了“是否真变了”
                if (string.Equals(_focusNodeId, value, StringComparison.Ordinal))
                {
                    return;
                }

                _focusNodeId = value;
                this.RaisePropertyChanged(nameof(FocusNodeId));
                this.RaisePropertyChanged(nameof(FocusNode));
                this.RaisePropertyChanged(nameof(HasFocusNode));
                this.RaisePropertyChanged(nameof(CanFocusSelection));
            }
        }

        /// <summary>聚焦锚点节点（按 Id 现解析；锚点已被删除时返回 null）</summary>
        public GraphNodeViewModel? FocusNode => FocusNodeId is { Length: > 0 } id ? GetNode(id) : null;

        /// <summary>处于聚焦模式且锚点仍有效（提示条与工具栏高亮依据）</summary>
        public bool HasFocusNode => IsFocusMode && FocusNode is not null;

        /// <summary>「聚焦到选中」可用性：有选中节点；已在聚焦中时还要求选中项不是当前锚点</summary>
        public bool CanFocusSelection => SelectedNode is not null
            && !(IsFocusMode && string.Equals(SelectedNode.Id, FocusNodeId, StringComparison.Ordinal));

        /// <summary>聚焦链路摘要（提示条文案：锚点名 + 上游/下游节点数）</summary>
        public string FocusSummary => HasFocusNode
            ? string.Format(
                LanguageManager.Instance["ARC_GraphFocusSummary"],
                FocusNode?.Name ?? string.Empty,
                _focusUpstreamCount,
                _focusDownstreamCount)
            : string.Empty;

        /// <summary>链路内上游节点数（不含锚点；聚焦摘要用）</summary>
        private int _focusUpstreamCount;

        /// <summary>链路内下游节点数（不含锚点；聚焦摘要用）</summary>
        private int _focusDownstreamCount;

        /// <summary>聚焦到选中节点（提示条按钮；空选中时不可用）</summary>
        public ReactiveCommand<RxVoid, RxVoid> FocusSelectionCommand { get; }

        /// <summary>退出聚焦（提示条「退出」按钮与 Esc）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExitFocusCommand { get; }

        /// <summary>聚焦开关（工具栏按钮与 F 键）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleFocusCommand { get; }

        /// <summary>
        /// 聚焦到当前选中节点（空选中无动作；已在聚焦中则换锚点）。
        /// 刻意不动视口：用户往往只想就地查看局部链路，自动取景会把他正在看的区域顶走。
        /// </summary>
        public void FocusSelection()
        {
            if (SelectedNode is not { } node)
            {
                return;
            }

            FocusNodeId = node.Id;
            IsFocusMode = true;
            RefreshFocusState();
        }

        /// <summary>退出聚焦（恢复正常观感；视口全程未变，无需还原）</summary>
        public void ExitFocus()
        {
            if (!IsFocusMode)
            {
                return;
            }

            IsFocusMode = false;
            FocusNodeId = null;
            RefreshFocusState();
        }

        /// <summary>聚焦开关（F 键/工具栏按钮）：已在聚焦中则退出，否则聚焦到选中节点</summary>
        public void ToggleFocus()
        {
            if (IsFocusMode)
            {
                ExitFocus();
            }
            else
            {
                FocusSelection();
            }
        }

        /// <summary>
        /// 重算聚焦观感：锚点的全部祖先与全部后代构成链路，链路内外的节点/连线分别置「链路内」与「淡化」。
        /// 只影响显示与命中（不改 InputIds/连线集合）：淡化的节点仍可点击看详情，淡化的连线不可选中/删除（防误删）。
        /// 锚点已失效时复位全部观感并退出聚焦。
        /// </summary>
        private void RefreshFocusState()
        {
            GraphNodeViewModel? anchor = FocusNode;
            if (anchor is null)
            {
                ResetFocusVisuals();
                if (IsFocusMode)
                {
                    // 锚点节点已不存在（删节点/撤销/重载）：静默退出，避免继续淡化整张画布
                    IsFocusMode = false;
                    FocusNodeId = null;
                }
                return;
            }

            // 先建上下游两侧邻接表，再双向广度遍历求连通闭包：O(V + E)，节点再多点选也不卡
            Dictionary<string, List<string>> downstream = new(StringComparer.Ordinal);
            Dictionary<string, List<string>> upstream = new(StringComparer.Ordinal);
            foreach (GraphConnectionViewModel connection in Connections)
            {
                AddNeighbor(downstream, connection.FromNode.Id, connection.ToNode.Id);
                AddNeighbor(upstream, connection.ToNode.Id, connection.FromNode.Id);
            }

            HashSet<string> ancestors = [anchor.Id];
            CollectReachable(anchor.Id, upstream, ancestors);
            HashSet<string> descendants = [anchor.Id];
            CollectReachable(anchor.Id, downstream, descendants);

            HashSet<string> related = [.. ancestors, .. descendants];

            foreach (GraphNodeViewModel node in Nodes)
            {
                bool inChain = related.Contains(node.Id);
                node.IsFocusDimmed = !inChain;
                node.IsFocusAnchor = string.Equals(node.Id, anchor.Id, StringComparison.Ordinal);
            }

            foreach (GraphConnectionViewModel connection in Connections)
            {
                // 两端都在链路内的边才算链路：链路外的节点本身仍然可见，只是不参与当前走向
                bool inChain = related.Contains(connection.FromNode.Id)
                    && related.Contains(connection.ToNode.Id);
                connection.IsFocusChain = inChain;
                connection.IsFocusDimmed = !inChain;
            }

            // 换锚点/刚进聚焦时，原来选中的连线可能已落在链外：直接清掉，避免“看不见选中却按 Delete 删掉它”
            if (SelectedConnection is { IsFocusChain: false })
            {
                SelectedConnection = null;
            }

            _focusUpstreamCount = ancestors.Count - 1;
            _focusDownstreamCount = descendants.Count - 1;
            this.RaisePropertyChanged(nameof(FocusSummary));
        }

        /// <summary>复位全部聚焦观感（未聚焦/退出聚焦/锚点失效时调用）</summary>
        private void ResetFocusVisuals()
        {
            foreach (GraphNodeViewModel node in Nodes)
            {
                node.IsFocusDimmed = false;
                node.IsFocusAnchor = false;
            }

            foreach (GraphConnectionViewModel connection in Connections)
            {
                connection.IsFocusChain = false;
                connection.IsFocusDimmed = false;
            }

            _focusUpstreamCount = 0;
            _focusDownstreamCount = 0;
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

        /// <summary>从起点沿邻接表广度遍历，把所有可达节点写入 <paramref name="visited"/>（含起点）。</summary>
        private static void CollectReachable(string startId, Dictionary<string, List<string>> adjacency, HashSet<string> visited)
        {
            Queue<string> pending = new();
            pending.Enqueue(startId);
            while (pending.Count > 0)
            {
                string current = pending.Dequeue();
                if (!adjacency.TryGetValue(current, out List<string>? neighbors))
                {
                    continue;
                }

                foreach (string next in neighbors)
                {
                    if (visited.Add(next))
                    {
                        pending.Enqueue(next);
                    }
                }
            }
        }

        #endregion

        #region 撤销重做（结构、位置与输出管理设置）

        private readonly GraphUndoHistory _history = new();

        /// <summary>拖动开始时暂存的「改动前」快照（DragCompleted 时比对位移决定是否入栈）</summary>
        private GraphStructureSnapshot? _pendingGesture;

        /// <summary>恢复过程中禁止再次入栈（回写字段会触发属性变更，避免自我污染）</summary>
        private bool _restoring;

        /// <summary>批量结构改动进行中：整批算一步，循环内的逐项回写不得各自入栈</summary>
        private bool _suppressStructurePush;

        /// <summary>批量重编号进行中：循环内逐项写排序号不得各自刷新排序视图（否则一次拖动 = N+1 次 Reset，行容器反复重建）</summary>
        private bool _suppressOutputSortRefresh;

        /// <summary>拖动排序开始时的「改动前」快照：整段拖动结束才入栈，一次拖拽只算一步（取消则作废）</summary>
        private GraphStructureSnapshot? _outputSortGesture;

        /// <summary>上游顺序拖动开始时的「改动前」快照（与输出项拖拽同一口径：整段拖动折算一步，取消则作废）</summary>
        private GraphStructureSnapshot? _inputOrderGesture;

        /// <summary>可撤销（工具栏按钮可用性）</summary>
        public bool CanUndo => _history.CanUndo;

        /// <summary>可重做（工具栏按钮可用性）</summary>
        public bool CanRedo => _history.CanRedo;

        /// <summary>是否有选中节点（工具栏复制/删除按钮可用性）</summary>
        public bool HasSelection => SelectedNode is not null;

        /// <summary>撤销上一步结构/位置改动</summary>
        public ReactiveCommand<RxVoid, RxVoid> UndoCommand { get; }

        /// <summary>重做已撤销的结构/位置改动</summary>
        public ReactiveCommand<RxVoid, RxVoid> RedoCommand { get; }

        /// <summary>
        /// 撤销/重做后请 View 把节点滚动到视口中央的回调（VM 不引用 View，
        /// 沿用 <see cref="RequestedNodeEditor"/> 的回调模式；空串 = 视口不动）。
        /// </summary>
        public Action<string>? RequestedRevealNode { get; set; }

        /// <summary>拍当前结构快照：集合顺序、入边、画布坐标与输出管理设置（节点参数不入栈）</summary>
        private GraphStructureSnapshot CaptureStructure() => new()
        {
            Entries = [.. Graph.Nodes.Select(n => new GraphStructureSnapshot.Entry(
                n, [.. n.InputIds], n.EditorX, n.EditorY, n.SortNumber, n.ParticipateInOverallJudge))],
            SelectedId = SelectedNode?.Id,
            OverallLevelSourceId = Graph.OverallLevelSourceId,
            OverallJudgeLogic = Graph.OverallJudgeLogic
        };

        /// <summary>改动前入栈（恢复过程与批量改动循环内不调用）</summary>
        private void PushStructure()
        {
            if (_restoring || _suppressStructurePush)
            {
                return;
            }

            _history.Push(CaptureStructure());
            RaiseHistoryFlags();
        }

        /// <summary>属性面板/节点编辑窗改排序号：每次改号算一步</summary>
        internal void PushStructureForSortChange() => PushStructure();

        /// <summary>输出管理改「参与总结果判定」勾选：与排序号同一口径，每次改动算一步</summary>
        internal void PushStructureForOutputManageChange() => PushStructure();

        /// <summary>拖动开始：暂存改动前结构（一次 DragStarted→DragCompleted 合为一步）</summary>
        internal void BeginStructureGesture() => _pendingGesture = CaptureStructure();

        /// <summary>
        /// 拖动结束：与暂存快照比对各节点坐标，确有位移才入栈（点选未拖动不产生空步骤）。
        /// </summary>
        internal void CommitStructureGesture()
        {
            if (_pendingGesture is not { } gesture)
            {
                return;
            }
            _pendingGesture = null;

            bool moved = false;
            foreach (GraphStructureSnapshot.Entry entry in gesture.Entries)
            {
                if (Math.Abs(entry.Node.EditorX - entry.X) >= 0.01
                    || Math.Abs(entry.Node.EditorY - entry.Y) >= 0.01)
                {
                    moved = true;
                    break;
                }
            }
            if (!moved)
            {
                return;
            }

            _history.Push(gesture);
            RaiseHistoryFlags();
        }

        /// <summary>
        /// 恢复到快照：只回写入边/坐标/排序号，节点内部参数保持当前值；
        /// 随后复用 <see cref="LoadNodes"/> 这条唯一重放路径重建 VM 与派生连线。
        /// </summary>
        private void ApplyStructure(GraphStructureSnapshot snapshot)
        {
            _restoring = true;
            try
            {
                string previousSelectedId = SelectedNode?.Id ?? string.Empty;
                HashSet<string> idsBeforeRestore = [.. Nodes.Select(n => n.Id)];

                // 1) 回写结构字段：入边/坐标/排序号/参与判定 + 两个图级设置（参数不进回退范围）
                foreach (GraphStructureSnapshot.Entry entry in snapshot.Entries)
                {
                    entry.Node.InputIds.Clear();
                    entry.Node.InputIds.AddRange(entry.InputIds);
                    entry.Node.EditorX = entry.X;
                    entry.Node.EditorY = entry.Y;
                    entry.Node.SortNumber = entry.SortNumber;
                    entry.Node.ParticipateInOverallJudge = entry.Participate;
                }
                Graph.OverallLevelSourceId = snapshot.OverallLevelSourceId;
                Graph.OverallJudgeLogic = snapshot.OverallJudgeLogic;

                // 2) 集合按快照顺序重建：不在快照里的实例被移出（撤销“新增”），
                //    曾被删除的实例按原位置放回（live 引用，参数完整）
                Graph.Nodes.Clear();
                Graph.Nodes.AddRange([.. snapshot.Entries.Select(e => e.Node)]);

                // 3) 旧连线先 Detach 再交给 LoadNodes 清空（反复撤销不累积事件订阅）
                foreach (GraphConnectionViewModel connection in Connections)
                {
                    connection.Detach();
                }
                // 旧 VM 随重建失效，选中态不能留在已废弃的连线 VM 上
                SelectedConnection = null;

                LoadNodes();                       // 重建 VM/派生连线/候选/重名校验/校验/画布扩展
                OutputSortView.Refresh();          // 排序号回写后拖动面板需显式重排（视图不实时排序）

                // 4) 还原选中 + 定位目标
                string revealId = ResolveRevealTarget(snapshot, previousSelectedId, idsBeforeRestore);
                GraphNodeViewModel? target = revealId.Length > 0 ? GetNode(revealId) : null;
                // 定位不到活节点时清空选中：重建后旧 VM 已全部作废，继续持有会把面板与工具栏指向废对象
                SelectedNode = target;
                RequestedRevealNode?.Invoke(revealId);

                NotifyDirty();                     // 撤销也是编辑，脏标记照旧由档案页「保存/放弃修改」裁决
            }
            finally
            {
                _restoring = false;
                RaiseHistoryFlags();
            }
        }

        /// <summary>
        /// 定位目标：优先「本次因撤销而重新出现的节点」（撤销删除/撤销接边），
        /// 否则沿用快照或恢复前的选中项；都为空返回空串（View 不动视口）。
        /// 自动整理这类全图位移因此落回当前选中节点，不会乱跳。
        /// </summary>
        private static string ResolveRevealTarget(
            GraphStructureSnapshot snapshot, string previousSelectedId, HashSet<string> idsBeforeRestore)
        {
            foreach (GraphStructureSnapshot.Entry entry in snapshot.Entries)
            {
                if (!idsBeforeRestore.Contains(entry.Node.Id))
                {
                    return entry.Node.Id;
                }
            }

            return string.IsNullOrEmpty(snapshot.SelectedId) ? previousSelectedId : snapshot.SelectedId;
        }

        private void Undo()
        {
            if (_history.TakeUndo(CaptureStructure()) is { } snapshot)
            {
                ApplyStructure(snapshot);
            }
        }

        private void Redo()
        {
            if (_history.TakeRedo(CaptureStructure()) is { } snapshot)
            {
                ApplyStructure(snapshot);
            }
        }

        private void RaiseHistoryFlags()
        {
            this.RaisePropertyChanged(nameof(CanUndo));
            this.RaisePropertyChanged(nameof(CanRedo));
        }

        #endregion

        #region 工具箱

        /// <summary>
        /// 算法处理分区的条目顺序（按操作习惯固定，不用 ToolId 字母序）：
        /// 两个坐标取值 → 两个区间统计 → 拐点检测 → 局部极值 → 数学表达式 → Otsu 阈值分割。
        /// </summary>
        private static readonly string[] AlgorithmToolOrder =
        [
            "Curve.Interpolate",
            "Curve.CoordinateEnhanced",
            "Curve.SectionStatistics",
            "Curve.SectionStatisticsEnhanced",
            "Curve.InflectionPoint",
            "Curve.LocalExtrema",
            "Math.Expression",
            "Curve.OtsuThreshold"
        ];

        /// <summary>输入适配器分区的条目顺序：曲线合并 → 移动滤波 → 低通滤波 → 二阶滤波</summary>
        private static readonly string[] InputAdapterToolOrder =
        [
            "Curve.Merge",
            "Filter.MovingAverage",
            "Filter.LowPass",
            "Filter.Butterworth"
        ];

        /// <summary>数据源输入曲线键候选（由构造时注入的模块 DataSources 动态生成）</summary>
        public IReadOnlyList<CurveOptionViewModel> SourceInputKeys { get; }

        /// <summary>模块声明的数据源清单（默认源回退/新建源节点用）</summary>
        private readonly IReadOnlyList<DataSourceDescriptor> _dataSources;

        /// <summary>
        /// 档案所属测试模块声明的老档案测试类型映射表（创建数据链向导导入老档案时用）。
        /// <b>null = 模块未声明</b>：向导据此拒绝导入并提示，绝不静默回落到扭力表——
        /// 扭力与虚位在 20-31 段编号重叠但语义不同，猜错表会把回程项建成去程链，现场极难归因。
        /// </summary>
        public LegacyTestTypeMapping? LegacyImportMapping { get; }

        /// <summary>
        /// 导入老档案时把其测试参数同步进当前档案的「测试参数」段（宿主编排注入；
        /// 无模块段编辑器或模块未实现导入能力时为 null，向导只建数据链、不动测试参数）。
        /// 返回 true 表示已写入本模块支持的字段。
        /// </summary>
        public Func<LegacyArchiveTestParameters, bool>? ImportLegacyTestParameters { get; set; }

        /// <summary>输入适配器分区工具（滤波等）</summary>
        public IReadOnlyList<ToolOptionViewModel> InputAdapterTools { get; }

        /// <summary>算法处理分区工具（拐点/统计/几何/表达式等）</summary>
        public IReadOnlyList<ToolOptionViewModel> AlgorithmTools { get; }

        /// <summary>数据校正分区工具（值/点/曲线校正）</summary>
        public IReadOnlyList<ToolOptionViewModel> CorrectionTools { get; }

        /// <summary>后处理输出分区工具（曲线输出：图例名/颜色/是否显示到界面）</summary>
        public IReadOnlyList<ToolOptionViewModel> PostOutputTools { get; }

        /// <summary>数据持久化分区工具（数据保存）</summary>
        public IReadOnlyList<ToolOptionViewModel> PersistenceTools { get; }

        #endregion

        #region 校验

        /// <summary>图级校验错误列表（无节点归属：循环依赖 / 节点 Id 为空 / Id 重复；状态栏显示，空列表=合法）</summary>
        public ObservableCollection<string> ValidationErrors { get; } = [];

        /// <summary>存在图级校验错误（节点级错误走节点「异常」徽标、悬浮卡异常行与节点编辑窗诊断区，不进这里）</summary>
        public bool HasValidationErrors => ValidationErrors.Count > 0;

        /// <summary>
        /// 禁用节点影响提示（启用节点的入边指向已禁用上游）：非阻塞，
        /// 不进 <see cref="ValidationErrors"/>、不影响整图可执行性，仅告知“这一轮下游拿不到该路数据”
        /// </summary>
        public ObservableCollection<string> DisabledNotices { get; } = [];

        /// <summary>存在禁用影响提示</summary>
        public bool HasDisabledNotices => DisabledNotices.Count > 0;

        #endregion

        #region 命令

        /// <summary>添加数据源节点（参数为输入曲线键 Value）</summary>
        public ReactiveCommand<string, RxVoid> AddSourceCommand { get; }

        /// <summary>按工具添加节点（Kind 由工具分区决定）</summary>
        public ReactiveCommand<ToolOptionViewModel, RxVoid> AddNodeCommand { get; }

        /// <summary>删除节点（级联清理入边连线）</summary>
        public ReactiveCommand<GraphNodeViewModel, RxVoid> RemoveNodeCommand { get; }

        /// <summary>复制节点（深拷贝 + 名称后缀查重，落位到源节点下方）</summary>
        public ReactiveCommand<GraphNodeViewModel, RxVoid> DuplicateNodeCommand { get; }

        /// <summary>
        /// 打开节点编辑窗口的回调（由 View 在构造后赋值：窗口创建属视图职责，
        /// VM 不引用 View 类型，也不会因 DI 未就绪而报错）。
        /// </summary>
        public Action<GraphNodeViewModel>? RequestedNodeEditor { get; set; }

        /// <summary>打开节点编辑窗口（右侧概览按钮与画布双击共用）</summary>
        public ReactiveCommand<GraphNodeViewModel, RxVoid> OpenNodeEditorCommand { get; }

        /// <summary>删除连线</summary>
        public ReactiveCommand<GraphConnectionViewModel, RxVoid> DisconnectCommand { get; }

        /// <summary>
        /// 打开「数据链创建向导」窗口的回调（由 View 在构造后赋值：开窗属视图职责，
        /// VM 不引用 View 类型，也不会因 DI 未就绪而报错）。画布左下角悬浮按钮触发。
        /// </summary>
        public Action? RequestedOpenWizard { get; set; }

        /// <summary>打开数据链创建向导（悬浮按钮命令；实际开窗经 <see cref="RequestedOpenWizard"/> 交回 View）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenWizardCommand { get; }

        /// <summary>
        /// 打开「测试预览」窗口的回调（由 View 在构造后赋值：开窗属视图职责，
        /// VM 不引用 View 类型，也不会因 DI 未就绪而报错）。工具栏按钮触发。
        /// </summary>
        public Action? RequestedOpenPreview { get; set; }

        /// <summary>打开测试预览窗口（工具栏按钮命令；实际开窗经 <see cref="RequestedOpenPreview"/> 交回 View）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenPreviewCommand { get; }

        /// <summary>
        /// 图编辑变更信号（任何会改变执行结果的编辑都会经 <see cref="NotifyDirty"/> 汇聚到此）：
        /// 参数/判定范围/分级/启用状态/连线结构变更后触发，供测试预览页做防抖自动重跑。
        /// </summary>
        public event EventHandler? PipelineChanged;

        /// <summary>档案名（导出预览结果时作为默认目录名；未接入档案页时为空）</summary>
        public string ArchiveName { get; }

        #region 画布尺寸与缩放（自由排布）

        /// <summary>缩放范围下限（Ctrl+滚轮/菜单缩放钳制；View 层也引用此常量，避免字面量与 VM 漂移）</summary>
        public const double ZoomMin = 0.25;

        /// <summary>缩放范围上限</summary>
        public const double ZoomMax = 2.0;

        private double _canvasWidth = 1600;
        /// <summary>画布逻辑宽度（节点越界自动扩展）</summary>
        public double CanvasWidth
        {
            get => _canvasWidth;
            private set => this.RaiseAndSetIfChanged(ref _canvasWidth, value);
        }

        private double _canvasHeight = 1400;
        /// <summary>画布逻辑高度（节点越界自动扩展）</summary>
        public double CanvasHeight
        {
            get => _canvasHeight;
            private set => this.RaiseAndSetIfChanged(ref _canvasHeight, value);
        }

        private double _zoom = 1.0;
        /// <summary>
        /// 画布缩放倍率（LayoutTransform；0.25~2.0）。
        /// 缩放变化即视为「视口移动」：顺带收掉选中节点——悬浮卡是独立 HWND，位置按节点算定一次，
        /// 缩放后不会跟随（会漂在旧屏幕位置盖住连线）。聚焦锚点不受影响（与选中解耦）。
        /// </summary>
        public double Zoom
        {
            get => _zoom;
            set
            {
                double zoom = Math.Clamp(value, ZoomMin, ZoomMax);
                if (_zoom == zoom)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _zoom, zoom);
                // Ctrl+滚轮缩放、右键缩放菜单、自适应显示都走这里，统一在这一处收卡片，避免各入口各写一遍
                SelectedNode = null;
            }
        }

        /// <summary>放大一档（+0.1）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ZoomInCommand { get; }

        /// <summary>缩小一档（-0.1）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ZoomOutCommand { get; }

        /// <summary>重置缩放（100%）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ResetZoomCommand { get; }

        /// <summary>自动整理：按 DAG 分层从左到右布局（源节点在左、输出节点在右，层内重心排序减少交叉）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AutoArrangeCommand { get; }

        /// <summary>自动排序整理：输出项统一排到最右列按排序号纵向排列，上游节点按下游重心自右向左跟随对齐</summary>
        public ReactiveCommand<RxVoid, RxVoid> AutoArrangeBySortCommand { get; }

        /// <summary>输出项列表视图（仅输出节点；按排序号升序，改号后显式刷新重排）。
        /// 输出管理三段（排序 / 总等级来源 / 参与判定）共用这一份视图，不得另建第二份列表造成不同步</summary>
        public ICollectionView OutputSortView { get; }

        /// <summary>曲线输出节点列表视图（仅后处理输出节点；输出管理第四段行内编辑用）。
        /// 与 <see cref="OutputSortView"/> 共用同一份 Nodes（增删节点由视图即时跟踪），
        /// 不建第二份节点列表；本段不参与拖动排序，故不带排序描述符</summary>
        public ICollectionView CurveOutputView { get; }

        private bool _isOutputManageOpen;

        /// <summary>输出管理面板展开状态（画布右侧浮层：输出排序 + 总等级来源 + 总结果判定）</summary>
        public bool IsOutputManageOpen
        {
            get => _isOutputManageOpen;
            set => this.RaiseAndSetIfChanged(ref _isOutputManageOpen, value);
        }

        /// <summary>展开/折叠输出管理面板</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleOutputManageCommand { get; }

        /// <summary>输出项拖拽排序命令（SortableListBehavior 的出口：行为不改集合，只把「谁移到第几位」交回这里）</summary>
        public ReactiveCommand<SortableListReorderRequest, RxVoid> MoveOutputSortItemCommand { get; }

        /// <summary>图级总等级来源输出节点 Id（null/空 = 不指定，工位不显示总等级）</summary>
        public string? OverallLevelSourceId => Graph.OverallLevelSourceId;

        /// <summary>未指定总等级来源（面板「不指定」单选项；setter 忽略 false，与节点行同一语义）</summary>
        public bool OverallLevelSourceNone
        {
            get => string.IsNullOrEmpty(Graph.OverallLevelSourceId);
            set
            {
                if (value)
                {
                    SetOverallLevelSource(null);
                }
            }
        }

        /// <summary>已指定总等级来源</summary>
        public bool HasLevelSource => !string.IsNullOrEmpty(Graph.OverallLevelSourceId);

        /// <summary>来源项已被禁用或隐藏（面板黄字提示：本轮不会产出总等级；Id 已悬空同样视为无效）</summary>
        public bool IsLevelSourceInvalid => Graph.OverallLevelSourceId is { Length: > 0 } sourceId
            ? GetNode(sourceId) is not ({ IsOutput: true, Enabled: true, IsHidden: false } and not null)
            : false;

        /// <summary>是否有输出项（面板空态提示依据；不用 OutputSortView 枚举，避免白跑一遍视图）</summary>
        public bool HasOutputItems => Nodes.Any(n => n.IsOutput);

        /// <summary>是否已挂曲线输出节点（第四段空态提示依据）</summary>
        public bool HasCurveOutputItems => Nodes.Any(n => n.IsPostOutput);

        /// <summary>总结果判定逻辑=与（单选；收到 false 即翻成另一态，与 GroupName「旧选项回写 false」语义自洽）</summary>
        public bool OverallJudgeIsAnd
        {
            get => Graph.OverallJudgeLogic == OverallJudgeLogic.And;
            set => SetOverallJudgeLogic(value ? OverallJudgeLogic.And : OverallJudgeLogic.Or);
        }

        /// <summary>总结果判定逻辑=或</summary>
        public bool OverallJudgeIsOr
        {
            get => Graph.OverallJudgeLogic == OverallJudgeLogic.Or;
            set => SetOverallJudgeLogic(value ? OverallJudgeLogic.Or : OverallJudgeLogic.And);
        }

        /// <summary>
        /// 指定总等级来源（null = 不指定）。改动前入栈（撤销可回退）；
        /// 只通知「旧来源行 + 新来源行」两行，不做全量 N 行广播
        /// </summary>
        internal void SetOverallLevelSource(string? id)
        {
            string? previous = Graph.OverallLevelSourceId;
            if (string.Equals(previous, id, StringComparison.Ordinal))
            {
                return;
            }

            PushStructure();
            Graph.OverallLevelSourceId = id;
            RaiseLevelSourceRow(previous);
            RaiseLevelSourceRow(id);
            RaiseOutputManageGraphFlags();
            NotifyDirty();
        }

        /// <summary>切换总结果判定逻辑（与/或）：改动前入栈；同值早退不产生空步骤</summary>
        internal void SetOverallJudgeLogic(OverallJudgeLogic logic)
        {
            if (Graph.OverallJudgeLogic == logic)
            {
                return;
            }

            PushStructure();
            Graph.OverallJudgeLogic = logic;
            RaiseOutputManageGraphFlags();
            NotifyDirty();
        }

        /// <summary>刷新输出管理面板全部绑定（图级设置 + 各输出行的来源选中态）</summary>
        internal void RaiseOutputManageFlags()
        {
            RaiseOutputManageGraphFlags();
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (node.IsOutput)
                {
                    node.RaiseOverallLevelSourceChanged();
                }
            }
        }

        /// <summary>只刷新图级设置项（行级互斥另有专门入口，避免单选行点击引发 N 行通知风暴）</summary>
        private void RaiseOutputManageGraphFlags()
        {
            this.RaisePropertyChanged(nameof(OverallLevelSourceId));
            this.RaisePropertyChanged(nameof(OverallLevelSourceNone));
            this.RaisePropertyChanged(nameof(HasLevelSource));
            this.RaisePropertyChanged(nameof(IsLevelSourceInvalid));
            this.RaisePropertyChanged(nameof(HasOutputItems));
            this.RaisePropertyChanged(nameof(HasCurveOutputItems));
            this.RaisePropertyChanged(nameof(OverallJudgeIsAnd));
            this.RaisePropertyChanged(nameof(OverallJudgeIsOr));
        }

        /// <summary>通知单个节点行的「总等级来源」选中态（空 Id 无需通知）</summary>
        private void RaiseLevelSourceRow(string? id)
        {
            if (!string.IsNullOrEmpty(id) && GetNode(id) is { } node)
            {
                node.RaiseOverallLevelSourceChanged();
            }
        }

        /// <summary>
        /// 节点越界自动扩画布（拖动/落点后调用；+80 padding）
        /// </summary>
        internal void EnsureCanvasFits(double x, double y)
        {
            CanvasWidth = Math.Max(CanvasWidth, Math.Ceiling(x + 80));
            CanvasHeight = Math.Max(CanvasHeight, Math.Ceiling(y + 80));
        }

        /// <summary>
        /// 自动整理节点布局：按 DAG 最长路径分层（源节点在最左列，输出节点在最右列），
        /// 列内按上游行号重心排序减少连线交叉，各列相对最高列垂直居中，列距/行距统一。
        /// 后处理输出分区走钉列：测试项输出与曲线输出同列，曲线输出排在其下方。
        /// 坐标写回即存档（EditorX/Y setter 触发脏状态）。
        /// </summary>
        private void AutoArrange()
        {
            if (Nodes.Count == 0)
            {
                return;
            }

            PushStructure(); // 全图位移算一步（改动前入栈）

            const double margin = 40;    // 画布四周留白
            const double columnGap = 90; // 列间水平空隙
            const double rowGap = 40;    // 行间垂直空隙
            const double columnStep = GraphConnectionViewModel.NodeWidth + columnGap;
            const double rowStep = GraphConnectionViewModel.NodeHeight + rowGap;

            // 1) 最长路径分层：col = 上游最大 col + 1
            Dictionary<string, int> levelById = ComputeNodeLevels();

            // 1') 后处理输出分区钉列：曲线输出不再自占一列，与测试项输出同列、排在其下方
            AnchorOutputPartitionColumns(levelById, levelById.Values.Max());

            // 2) 按层分列（初始顺序保留当前纵向相对关系，布局结果稳定）
            int maxLevel = levelById.Values.Max();
            List<GraphNodeViewModel>[] columns = new List<GraphNodeViewModel>[maxLevel + 1];
            for (int col = 0; col <= maxLevel; col++)
            {
                columns[col] = [];
            }
            foreach (GraphNodeViewModel node in Nodes
                .OrderBy(n => n.Node.EditorY)
                .ThenBy(n => n.Node.EditorX)
                .ThenBy(n => n.Node.Id, StringComparer.Ordinal))
            {
                columns[levelById[node.Node.Id]].Add(node);
            }

            // 3) 列内按上游重心（已定行号均值）排序减少交叉；记录本列行号供右列使用
            Dictionary<string, int> rowById = new(StringComparer.Ordinal);
            foreach (List<GraphNodeViewModel> column in columns)
            {
                column.Sort((a, b) =>
                {
                    // 同列内先比分区纵向次序（曲线输出恒排在测试项输出之下），再按上游重心
                    int cmp = OutputColumnStackRank(a).CompareTo(OutputColumnStackRank(b));
                    if (cmp != 0)
                    {
                        return cmp;
                    }
                    cmp = UpstreamBarycenter(a).CompareTo(UpstreamBarycenter(b));
                    if (cmp != 0)
                    {
                        return cmp;
                    }
                    cmp = a.Node.EditorY.CompareTo(b.Node.EditorY);
                    return cmp != 0 ? cmp : string.CompareOrdinal(a.Node.Id, b.Node.Id);
                });

                for (int row = 0; row < column.Count; row++)
                {
                    rowById[column[row].Node.Id] = row;
                }
            }

            // 4) 写入坐标：各列以最高列为基准垂直居中，行距统一
            int maxRows = columns.Max(c => c.Count);
            double totalHeight = maxRows * GraphConnectionViewModel.NodeHeight + (maxRows - 1) * rowGap;
            for (int col = 0; col <= maxLevel; col++)
            {
                List<GraphNodeViewModel> column = columns[col];
                double columnHeight = column.Count * GraphConnectionViewModel.NodeHeight + (column.Count - 1) * rowGap;
                double startY = margin + (totalHeight - columnHeight) / 2;
                for (int row = 0; row < column.Count; row++)
                {
                    column[row].EditorX = margin + col * columnStep;
                    column[row].EditorY = Math.Round(startY + row * rowStep);
                }
            }

            // 5) 画布随内容扩展（只扩不缩，与拖动行为一致）
            EnsureCanvasFits(
                margin + maxLevel * columnStep + GraphConnectionViewModel.NodeWidth,
                margin + totalHeight);

            double UpstreamBarycenter(GraphNodeViewModel node)
            {
                double sum = 0;
                int count = 0;
                foreach (string inputId in node.Node.InputIds)
                {
                    if (rowById.TryGetValue(inputId, out int row))
                    {
                        sum += row;
                        count++;
                    }
                }
                return count > 0 ? sum / count : double.MaxValue; // 无已定位上游（数据异常）排到列底
            }
        }

        /// <summary>
        /// 自动排序整理节点布局：输出项统一排到最右列，按排序号从小到大自上而下排列；
        /// 曲线输出与输出项同列、接在输出项之下（无排序号可依据，保持当前纵向相对关系）；
        /// 其余列自右向左按「下游重心」对齐（上游节点跟随其所连下游的纵向位置，减少连线交叉），
        /// 各列共用同一套全局行槽，保证上游与输出纵向对齐。
        /// 坐标写回即存档（EditorX/Y setter 触发脏状态）。
        /// </summary>
        private void AutoArrangeBySort()
        {
            if (Nodes.Count == 0)
            {
                return;
            }

            PushStructure(); // 全图位移算一步（改动前入栈）

            const double margin = 40;    // 画布四周留白
            const double columnGap = 90; // 列间水平空隙
            const double rowGap = 40;    // 行间垂直空隙
            const double columnStep = GraphConnectionViewModel.NodeWidth + columnGap;
            const double rowStep = GraphConnectionViewModel.NodeHeight + rowGap;

            // 1) 最长路径分层 + 终点节点统一列：数据持久化节点落到最右列，
            //    测试项输出锚定其左侧一列（无持久化节点时输出即最右列，保持旧行为），
            //    曲线输出与测试项输出同列、纵向排在其下方
            Dictionary<string, int> levelById = ComputeNodeLevels();
            int maxLevel = levelById.Values.Max();
            AnchorOutputPartitionColumns(levelById, maxLevel);
            List<GraphNodeViewModel> outputs = [.. Nodes.Where(n => n.Node.Kind == NodeKind.Output)];
            List<GraphNodeViewModel> postOutputs = [.. Nodes.Where(n => n.Node.Kind == NodeKind.PostOutput)];

            // 2) 下游索引（nodeId → 引用它的下游节点）
            Dictionary<string, List<GraphNodeViewModel>> downstreamById = new(StringComparer.Ordinal);
            foreach (GraphNodeViewModel node in Nodes)
            {
                foreach (string inputId in node.Node.InputIds)
                {
                    if (!downstreamById.TryGetValue(inputId, out List<GraphNodeViewModel>? downstream))
                    {
                        downstreamById[inputId] = downstream = [];
                    }
                    downstream.Add(node);
                }
            }

            // 3) 全局行槽定位：各列共用行号，保证上游与输出纵向对齐
            Dictionary<string, double> rowById = new(StringComparer.Ordinal);

            // 3a) 最右列：输出项按排序号从小到大（同号保持当前纵向相对关系）
            outputs.Sort((a, b) =>
            {
                int cmp = a.Node.SortNumber.CompareTo(b.Node.SortNumber);
                if (cmp != 0)
                {
                    return cmp;
                }
                cmp = a.Node.EditorY.CompareTo(b.Node.EditorY);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Node.Id, b.Node.Id);
            });
            for (int row = 0; row < outputs.Count; row++)
            {
                rowById[outputs[row].Node.Id] = row;
            }

            // 3a') 曲线输出接在同一列的测试项输出之下（无排序号可依据，保持当前纵向相对关系）
            postOutputs.Sort((a, b) =>
            {
                int cmp = a.Node.EditorY.CompareTo(b.Node.EditorY);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Node.Id, b.Node.Id);
            });
            for (int row = 0; row < postOutputs.Count; row++)
            {
                rowById[postOutputs[row].Node.Id] = outputs.Count + row;
            }

            // 3b) 其余列自右向左：按下游重心排序，行号取下游已定位行均值（冲突向后顺延，保持列内顺序）
            double maxRow = outputs.Count + postOutputs.Count > 0 ? outputs.Count + postOutputs.Count - 1 : -1;
            for (int col = maxLevel; col >= 0; col--)
            {
                List<GraphNodeViewModel> column = [.. Nodes
                    .Where(n => levelById[n.Node.Id] == col && !rowById.ContainsKey(n.Node.Id))];
                if (column.Count == 0)
                {
                    continue;
                }
                column.Sort((a, b) =>
                {
                    int cmp = DownstreamBarycenter(a).CompareTo(DownstreamBarycenter(b));
                    if (cmp != 0)
                    {
                        return cmp;
                    }
                    cmp = a.Node.EditorY.CompareTo(b.Node.EditorY);
                    return cmp != 0 ? cmp : string.CompareOrdinal(a.Node.Id, b.Node.Id);
                });

                double previousRow = double.NegativeInfinity;
                foreach (GraphNodeViewModel node in column)
                {
                    double barycenter = DownstreamBarycenter(node);
                    double row = double.IsPositiveInfinity(barycenter) ? maxRow + 1 : Math.Round(barycenter);
                    row = Math.Max(row, previousRow + 1);
                    rowById[node.Node.Id] = row;
                    previousRow = row;
                }
                maxRow = Math.Max(maxRow, rowById[column[^1].Node.Id]);
            }

            // 4) 写入坐标：X 按列、Y 按全局行槽
            foreach (GraphNodeViewModel node in Nodes)
            {
                node.EditorX = margin + levelById[node.Node.Id] * columnStep;
                node.EditorY = Math.Round(margin + rowById[node.Node.Id] * rowStep);
            }

            // 5) 画布随内容扩展（只扩不缩，与拖动行为一致）
            EnsureCanvasFits(
                margin + maxLevel * columnStep + GraphConnectionViewModel.NodeWidth,
                margin + maxRow * rowStep + GraphConnectionViewModel.NodeHeight);

            double DownstreamBarycenter(GraphNodeViewModel node)
            {
                if (!downstreamById.TryGetValue(node.Node.Id, out List<GraphNodeViewModel>? downstream))
                {
                    return double.PositiveInfinity; // 无下游（孤立/悬空节点）排到列底
                }
                double sum = 0;
                int count = 0;
                foreach (GraphNodeViewModel d in downstream)
                {
                    if (rowById.TryGetValue(d.Node.Id, out double row))
                    {
                        sum += row;
                        count++;
                    }
                }
                return count > 0 ? sum / count : double.PositiveInfinity;
            }
        }

        /// <summary>最长路径分层：col = 上游最大 col + 1（记忆化递归；异常数据成环时先占位防止递归失控）</summary>
        private Dictionary<string, int> ComputeNodeLevels()
        {
            Dictionary<string, int> levelById = new(StringComparer.Ordinal);
            int ResolveLevel(GraphNodeViewModel node)
            {
                if (levelById.TryGetValue(node.Node.Id, out int cached))
                {
                    return cached;
                }
                levelById[node.Node.Id] = 0; // 先占位：异常数据成环时防止递归失控
                int level = 0;
                foreach (string inputId in node.Node.InputIds)
                {
                    if (GetNode(inputId) is { } upstream)
                    {
                        level = Math.Max(level, ResolveLevel(upstream) + 1);
                    }
                }
                levelById[node.Node.Id] = level;
                return level;
            }
            foreach (GraphNodeViewModel node in Nodes)
            {
                ResolveLevel(node);
            }
            return levelById;
        }

        /// <summary>
        /// 后处理输出分区钉列（两种自动整理共用）：数据持久化占最右列，测试项输出锚定其左侧一列
        /// （无持久化节点时即最右列），曲线输出与测试项输出同列。
        /// 曲线输出在数据链上只是「显示 + 透传」，纯拓扑分层会把它顶成单独一列，
        /// 与「同一分区同一列」的界面语义不一致，故统一在此覆盖；纵向次序由调用方决定
        /// （见 <see cref="OutputColumnStackRank"/> 与自动排序整理里的曲线输出行槽）。
        /// </summary>
        private void AnchorOutputPartitionColumns(Dictionary<string, int> levelById, int maxLevel)
        {
            List<GraphNodeViewModel> persistences = [.. Nodes.Where(n => n.Node.Kind == NodeKind.Persistence)];
            int outputAnchor = persistences.Count > 0 ? Math.Max(0, maxLevel - 1) : maxLevel;
            foreach (GraphNodeViewModel persistence in persistences)
            {
                levelById[persistence.Node.Id] = maxLevel;
            }
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (node.Node.Kind is NodeKind.Output or NodeKind.PostOutput)
                {
                    levelById[node.Node.Id] = outputAnchor;
                }
            }
        }

        /// <summary>输出列内纵向次序：测试项输出在上、曲线输出在下；其余节点不贡献次序（与本方法同列时按重心排）</summary>
        private static int OutputColumnStackRank(GraphNodeViewModel node)
        {
            return node.Node.Kind == NodeKind.PostOutput ? 1 : 0;
        }

        /// <summary>
        /// 拖动排序：把 dragged 移到 target 位置，并按新顺序重排全部排序号（1..N，顺带消除手工编辑产生的重号）。
        /// 本方法不入栈：拖动中的实时重排由 <see cref="SortableListReorderRequest"/> 的阶段统一收敛成一步。
        /// </summary>
        internal void MoveOutputSortItem(GraphNodeViewModel dragged, GraphNodeViewModel target)
        {
            List<GraphNodeViewModel> ordered = [.. OutputSortView.Cast<GraphNodeViewModel>()];
            int from = ordered.IndexOf(dragged);
            int to = ordered.IndexOf(target);
            if (from < 0 || to < 0 || from == to)
            {
                return;
            }

            ordered.RemoveAt(from);
            ordered.Insert(to, dragged);

            // 循环内逐项写排序号要抑制各自的入栈与刷新：一次拖动重排 = 一步，
            // 历史由首条请求拍快照、收尾时统一入栈（见 MoveOutputSortItem(SortableListReorderRequest)）
            bool outerPushSuppress = _suppressStructurePush;
            bool outerRefreshSuppress = _suppressOutputSortRefresh;
            _suppressStructurePush = true;
            _suppressOutputSortRefresh = true;
            try
            {
                for (int i = 0; i < ordered.Count; i++)
                {
                    ordered[i].SortNumber = i + 1;
                }
            }
            finally
            {
                _suppressStructurePush = outerPushSuppress;
                _suppressOutputSortRefresh = outerRefreshSuppress;
            }

            // 重编号循环里逐项写的排序号不再各自刷新（N 项就是 N 次 Reset、行容器反复重建，
            // 拖动排序的「原位留空」与让位补间会被打断），这里统一刷一次
            OutputSortView.Refresh();
        }

        /// <summary>
        /// 输出项拖拽排序：行为只把「哪一项移到第几位、处在哪个阶段」交回来，
        /// 排序语义（重编号 + 刷新 + 整段一步入栈）全在这里。
        /// </summary>
        private void MoveOutputSortItem(SortableListReorderRequest request)
        {
            if (request.Item is not GraphNodeViewModel dragged)
            {
                return;
            }

            switch (request.Phase)
            {
                case SortableListReorderPhase.Cancelled:
                    // 取消：先作废快照（本次拖拽不留历史），再把项移回起始位
                    _outputSortGesture = null;
                    MoveOutputSortItemToIndex(dragged, request.NewIndex);
                    return;

                case SortableListReorderPhase.Completed:
                    CommitOutputSortDrag();
                    return;

                default:
                    // 首条实时重排才拍「拖动前」快照（必须早于本次改号），后续重排共用同一份
                    _outputSortGesture ??= CaptureStructure();
                    MoveOutputSortItemToIndex(dragged, request.NewIndex);
                    return;
            }
        }

        /// <summary>按目标下标落实一次实时重排（拖动中的每条请求都走这里）</summary>
        private void MoveOutputSortItemToIndex(GraphNodeViewModel dragged, int index)
        {
            // 目标下标与拖拽时的视图同源：拖动期间列表呈现的就是 OutputSortView 的顺序
            GraphNodeViewModel? target = OutputSortView.Cast<GraphNodeViewModel>().ElementAtOrDefault(index);
            if (target is null)
            {
                return;
            }

            MoveOutputSortItem(dragged, target);
        }

        /// <summary>拖动正常结束：顺序确已改变才把「拖动前」快照入栈（整段拖动 = 一步）</summary>
        private void CommitOutputSortDrag()
        {
            if (_outputSortGesture is not { } gesture)
            {
                return;
            }
            _outputSortGesture = null;

            if (!gesture.Entries.Any(entry => entry.SortNumber != entry.Node.SortNumber))
            {
                return;
            }

            _history.Push(gesture);
            RaiseHistoryFlags();
        }

        /// <summary>输出项排序号变化：刷新排序面板视图（属性面板手工改号后列表重排；拖动重排的批量重编号由 <see cref="MoveOutputSortItem(GraphNodeViewModel, GraphNodeViewModel)"/> 统一刷新）</summary>
        internal void NotifyOutputSortChanged()
        {
            if (_suppressOutputSortRefresh)
            {
                return;
            }

            OutputSortView.Refresh();
        }

        #endregion

        #endregion

        /// <summary>
        /// 创建数据链图编辑器。
        /// </summary>
        /// <param name="graph">图定义（档案副本内对象）</param>
        /// <param name="toolRegistry">数据处理工具注册表</param>
        /// <param name="notifyDirty">脏状态通知回调（透传至档案页 IsDirty）</param>
        /// <param name="dataSources">模块声明的数据源清单（档案页按档案 ModuleId 解析后注入；空则候选为空）</param>
        /// <param name="archiveName">档案名（预览导出默认目录名；可空）</param>
        public GraphEditorViewModel(ProcessingGraphDefinition graph,
            IDataProcessingToolRegistry toolRegistry, Action notifyDirty, IReadOnlyList<DataSourceDescriptor>? dataSources = null,
            string? archiveName = null, LegacyTestTypeMapping? legacyImportMapping = null)
        {
            Graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _toolRegistry = toolRegistry ?? throw new ArgumentNullException(nameof(toolRegistry));
            _notifyDirty = notifyDirty ?? throw new ArgumentNullException(nameof(notifyDirty));
            ArchiveName = archiveName ?? string.Empty;
            // 不回落默认表：未声明就保持 null，由向导拒绝导入并提示（见 GraphCreationWizardViewModel）
            LegacyImportMapping = legacyImportMapping;

            // 数据源键候选动态化：清单来自模块描述符，图编辑器不再认识具体数据源
            _dataSources = dataSources ?? [];
            SourceInputKeys = [.. _dataSources.Select(s => CurveOptionViewModel.Create(s.Key, s.DisplayNameResKey, s.DefaultColorHex))];

            // 工具目录按分区分组（测试项输出不对应注册表工具，但作为内置条目占后处理输出分区首位，
            // 与曲线输出同列同交互；Output 分区的真实工具=后处理输出工具，落为后处理输出节点）
            List<ToolOptionViewModel> adapters = [];
            List<ToolOptionViewModel> algorithms = [];
            List<ToolOptionViewModel> corrections = [];
            List<ToolOptionViewModel> postOutputs =
            [
                new()
                {
                    ToolId = string.Empty,
                    DisplayName = LanguageManager.Instance["ARC_GraphOutputItem"],
                    Description = LanguageManager.Instance["ARC_GraphOutputItemToolHint"],
                    Category = ToolCategory.Output,
                    IsBuiltinOutputItem = true
                }
            ];
            List<ToolOptionViewModel> persistences = [];
            // 分区内顺序取固定表（见 AlgorithmToolOrder/InputAdapterToolOrder）；不在表内的工具
            // （后续新增）排在同分区末尾，再按 ToolId 兜底，保证顺序稳定且不会插到已排定的条目中间
            foreach (IDataProcessingTool tool in _toolRegistry.GetAll()
                .OrderBy(t => ToolSortIndex(t.Category, t.ToolId))
                .ThenBy(t => t.ToolId, StringComparer.Ordinal))
            {
                ToolOptionViewModel option = new()
                {
                    ToolId = tool.ToolId,
                    DisplayName = tool.DisplayName,
                    Description = tool.Description,
                    Category = tool.Category
                };

                switch (tool.Category)
                {
                    case ToolCategory.InputAdapter:
                        adapters.Add(option);
                        break;
                    case ToolCategory.Algorithm:
                        algorithms.Add(option);
                        break;
                    case ToolCategory.Correction:
                        corrections.Add(option);
                        break;
                    case ToolCategory.Output:
                        postOutputs.Add(option);
                        break;
                    case ToolCategory.Persistence:
                        persistences.Add(option);
                        break;
                }
            }
            InputAdapterTools = adapters;
            AlgorithmTools = algorithms;
            CorrectionTools = corrections;
            PostOutputTools = postOutputs;
            PersistenceTools = persistences;

            AddSourceCommand = ReactiveCommand.Create<string>(AddSource);
            AddNodeCommand = ReactiveCommand.Create<ToolOptionViewModel>(AddNode);
            RemoveNodeCommand = ReactiveCommand.Create<GraphNodeViewModel>(RemoveNode);
            DuplicateNodeCommand = ReactiveCommand.Create<GraphNodeViewModel>(DuplicateNode);
            OpenNodeEditorCommand = ReactiveCommand.Create<GraphNodeViewModel>(node => RequestedNodeEditor?.Invoke(node));
            OpenWizardCommand = ReactiveCommand.Create(() => RequestedOpenWizard?.Invoke());
            OpenPreviewCommand = ReactiveCommand.Create(() => RequestedOpenPreview?.Invoke());
            DisconnectCommand = ReactiveCommand.Create<GraphConnectionViewModel>(Disconnect);
            ZoomInCommand = ReactiveCommand.Create(() => { Zoom = Math.Clamp(Zoom + 0.1, ZoomMin, ZoomMax); });
            ZoomOutCommand = ReactiveCommand.Create(() => { Zoom = Math.Clamp(Zoom - 0.1, ZoomMin, ZoomMax); });
            ResetZoomCommand = ReactiveCommand.Create(() => { Zoom = 1.0; });
            AutoArrangeCommand = ReactiveCommand.Create(AutoArrange);
            AutoArrangeBySortCommand = ReactiveCommand.Create(AutoArrangeBySort);
            ToggleOutputManageCommand = ReactiveCommand.Create(() =>
            {
                // 打开/关闭输出管理都先取消画布选中：右侧节点卡与浮层互不遮挡，也不留下“看不见的选中对象”被 Delete 误删
                SelectedNode = null;
                SelectedConnection = null;
                IsOutputManageOpen = !IsOutputManageOpen;
            });
            MoveOutputSortItemCommand = ReactiveCommand.Create<SortableListReorderRequest>(MoveOutputSortItem);
            FocusSelectionCommand = ReactiveCommand.Create(FocusSelection);
            ExitFocusCommand = ReactiveCommand.Create(ExitFocus);
            ToggleFocusCommand = ReactiveCommand.Create(ToggleFocus);
            UndoCommand = ReactiveCommand.Create(Undo, this.WhenAnyValue(x => x.CanUndo));
            RedoCommand = ReactiveCommand.Create(Redo, this.WhenAnyValue(x => x.CanRedo));

            // 输出项排序视图：仅输出节点 + 按排序号升序。注意：不可开启 IsLiveSorting——
            // 实时排序与 Filter 组合会在首次排序号变化后丢失过滤（算法/输入节点混入列表），
            // 排序号变化由 NotifyOutputSortChanged 显式 Refresh 驱动重排。
            ListCollectionView outputSortView = new(Nodes);
            outputSortView.Filter = o => o is GraphNodeViewModel { IsOutput: true };
            outputSortView.SortDescriptions.Add(new SortDescription(
                nameof(GraphNodeViewModel.SortNumber), ListSortDirection.Ascending));
            OutputSortView = outputSortView;

            // 曲线输出段视图：同一份 Nodes 上再加一个按分区过滤的视图（不另建节点列表）
            ListCollectionView curveOutputView = new(Nodes);
            curveOutputView.Filter = o => o is GraphNodeViewModel { IsPostOutput: true };
            CurveOutputView = curveOutputView;

            LoadNodes();
        }

        /// <summary>
        /// 工具箱分区的排序位（同分区的条目按此值升序）：输入适配器/算法取固定顺序表内的下标，
        /// 未列出的工具返回表长度（排在同分区末尾）；其余分区不参与顺序表（返回 0，靠 ToolId 兜底）。
        /// </summary>
        private static int ToolSortIndex(ToolCategory category, string toolId)
        {
            string[]? order = category switch
            {
                ToolCategory.InputAdapter => InputAdapterToolOrder,
                ToolCategory.Algorithm => AlgorithmToolOrder,
                _ => null
            };

            if (order is null)
            {
                return 0;
            }

            int index = Array.IndexOf(order, toolId);
            return index >= 0 ? index : order.Length;
        }

        #region 装载

        /// <summary>从图定义装载节点 VM 与派生连线</summary>
        private void LoadNodes()
        {
            Nodes.Clear();
            Connections.Clear();

            foreach (GraphNode node in Graph.Nodes)
            {
                Nodes.Add(new GraphNodeViewModel(this, node));
            }

            // 连线由 InputIds 派生（全部节点建好后才能解析引用）
            foreach (GraphNodeViewModel node in Nodes)
            {
                foreach (string inputId in node.Node.InputIds)
                {
                    GraphNodeViewModel? upstream = GetNode(inputId);
                    if (upstream is not null)
                    {
                        Connections.Add(new GraphConnectionViewModel(upstream, node));
                    }
                }
            }

            foreach (GraphNodeViewModel node in Nodes)
            {
                node.RefreshCandidates();
                node.RevalidateNodeName();
            }

            // 旧档案排序号迁移：未携带排序号（0）的输出项按定义顺序补入未占用的小号
            // （迁移不是用户操作：经 VM setter 补号不得产生撤销步骤；不得抹除外层批量作用域）
            bool outerSuppress = _suppressStructurePush;
            _suppressStructurePush = true;
            try
            {
                NormalizeOutputSortNumbers();
            }
            finally
            {
                _suppressStructurePush = outerSuppress;
            }

            // 装载后按节点包围盒扩画布（旧档案越界节点可见）
            double maxX = 0, maxY = 0;
            foreach (GraphNodeViewModel node in Nodes)
            {
                maxX = Math.Max(maxX, node.EditorX + GraphConnectionViewModel.NodeWidth);
                maxY = Math.Max(maxY, node.EditorY + GraphConnectionViewModel.NodeHeight);
            }
            EnsureCanvasFits(maxX, maxY);

            RefreshValidation();
            RefreshFocusState();   // 节点/连线集合是全新的，按当前锚点重新着色（锚点已不在则自动退出聚焦）
        }

        /// <summary>旧档案排序号迁移（SortNumber=0）：按定义顺序补入未占用的小号，保证界面显示与保存稳定有序</summary>
        private void NormalizeOutputSortNumbers()
        {
            List<GraphNodeViewModel> outputs = [.. Nodes.Where(n => n.Node.Kind == NodeKind.Output)];
            if (!outputs.Any(n => n.SortNumber <= 0))
            {
                return;
            }

            HashSet<int> used = [.. outputs.Where(n => n.SortNumber > 0).Select(n => n.SortNumber)];
            int candidate = 1;
            foreach (GraphNodeViewModel node in outputs)
            {
                if (node.SortNumber > 0)
                {
                    continue;
                }

                while (used.Contains(candidate))
                {
                    candidate++;
                }

                node.SortNumber = candidate;
                used.Add(candidate);
            }
        }

        /// <summary>
        /// 整图替换（向导生成用）：旧结构入栈为一步可撤销，随后按新节点集合重建 VM。
        /// 生成侧语义校验（工具可用性/数据源/区间）由向导在调用前完成，此处只做结构替换与视图刷新。
        /// </summary>
        /// <param name="nodes">新图节点（Id/入边/坐标/参数均已就绪）</param>
        /// <param name="overallLevelSourceId">总等级来源输出节点 Id（null = 不输出总等级）</param>
        /// <returns>null = 成功；非 null = 本地化失败原因（与 <see cref="TryConnect"/> 同一提示口径）</returns>
        internal string? ReplaceGraph(IReadOnlyList<GraphNode> nodes, string? overallLevelSourceId)
        {
            if (nodes is null || nodes.Count == 0)
            {
                return LanguageManager.Instance["ARC_GraphReplaceEmpty"];
            }

            // 先入栈（在 suppress 之前）：快照持有旧节点实例，撤销能把整张旧图连参数原样放回
            PushStructure();

            bool outerSuppress = _suppressStructurePush;
            _suppressStructurePush = true;
            try
            {
                // 旧连线先 Detach 再交给 LoadNodes 清空（反复替换不累积事件订阅）
                foreach (GraphConnectionViewModel connection in Connections)
                {
                    connection.Detach();
                }
                // 旧 VM 随重建失效：选中态不能留在已废弃的节点/连线 VM 上
                SelectedConnection = null;
                SelectedNode = null;

                Graph.Nodes.Clear();
                Graph.Nodes.AddRange(nodes);
                Graph.OverallLevelSourceId = overallLevelSourceId;
                Graph.OverallJudgeLogic = OverallJudgeLogic.And;

                LoadNodes();                       // 重建 VM/派生连线/候选/重名校验/校验/画布扩展
            }
            finally
            {
                _suppressStructurePush = outerSuppress;
            }

            OutputSortView.Refresh();              // 排序号与节点集都换了，排序面板需显式重排
            NotifyDirty();                         // 替换也是编辑，脏标记照旧由档案页「保存/放弃修改」裁决
            return null;
        }

        #endregion

        #region 节点操作

        /// <summary>分区泳道列 X 坐标（双击/右键菜单默认堆叠落位用；拖拽落点不再锁定）</summary>
        internal static double ZoneX(NodeKind kind) => kind switch
        {
            NodeKind.Source => 40,
            NodeKind.InputAdapter => 316,
            NodeKind.Algorithm => 592,
            NodeKind.Output => 868,
            NodeKind.Persistence => 1144,
            _ => 592
        };

        /// <summary>添加数据源节点（自动堆叠落位；命令/右键菜单用）</summary>
        private void AddSource(string? inputKey)
        {
            if (string.IsNullOrWhiteSpace(inputKey))
            {
                // 无参回退模块声明的默认数据源（IsDefault 首项，无则首项）
                inputKey = (_dataSources.FirstOrDefault(s => s.IsDefault) ?? _dataSources.FirstOrDefault())?.Key ?? string.Empty;
                if (inputKey.Length == 0)
                {
                    return;
                }
            }

            GraphNode node = CreateSourceNode(inputKey);
            (node.EditorX, node.EditorY) = GetPlacementPosition(NodeKind.Source);

            AddNodeInternal(node);
        }

        /// <summary>拖拽落点添加数据源节点（自由落点；画布越界自动扩展）</summary>
        internal void AddSourceAt(string inputKey, double canvasX, double canvasY)
        {
            if (string.IsNullOrWhiteSpace(inputKey))
            {
                return;
            }

            GraphNode node = CreateSourceNode(inputKey);
            node.EditorX = Math.Max(0, Math.Round(canvasX));
            node.EditorY = Math.Max(0, Math.Round(canvasY));

            AddNodeInternal(node);
            EnsureCanvasFits(node.EditorX + GraphConnectionViewModel.NodeWidth, node.EditorY + GraphConnectionViewModel.NodeHeight);
        }

        /// <summary>按工具添加节点（自动堆叠落位；双击/右键菜单用）</summary>
        private void AddNode(ToolOptionViewModel? option)
        {
            if (option is null)
            {
                return;
            }

            GraphNode node = CreateNodeFromTool(option);
            (node.EditorX, node.EditorY) = GetPlacementPosition(node.Kind);

            AddNodeInternal(node);
        }

        /// <summary>拖拽落点按工具添加节点（自由落点；画布越界自动扩展）</summary>
        internal void AddNodeAt(ToolOptionViewModel option, double canvasX, double canvasY)
        {
            GraphNode node = CreateNodeFromTool(option);
            node.EditorX = Math.Max(0, Math.Round(canvasX));
            node.EditorY = Math.Max(0, Math.Round(canvasY));

            AddNodeInternal(node);
            EnsureCanvasFits(node.EditorX + GraphConnectionViewModel.NodeWidth, node.EditorY + GraphConnectionViewModel.NodeHeight);
        }

        /// <summary>构造数据源节点（Go/Back/Total 绑定）</summary>
        private GraphNode CreateSourceNode(string inputKey)
        {
            DataKind sourceKind = ResolveSourceKind(inputKey);
            return new GraphNode
            {
                Id = GenerateNodeId(),
                Kind = NodeKind.Source,
                Name = GetUniqueNodeName(NodeKind.Source, inputKey),
                InputKey = inputKey,
                SourceKind = sourceKind == DataKind.Curve ? DataKind.None : sourceKind
            };
        }

        /// <summary>按模块声明的数据源描述符解析产出类型（找不到/曲线回退 Curve）。</summary>
        internal DataKind ResolveSourceKind(string? inputKey) =>
            _dataSources.FirstOrDefault(s => string.Equals(s.Key, inputKey, StringComparison.Ordinal))?.Kind ?? DataKind.Curve;

        /// <summary>按工具构造节点（Kind 由分区决定；默认参数按目录初始化）</summary>
        private GraphNode CreateNodeFromTool(ToolOptionViewModel option)
        {
            // 内置测试项输出条目：不走工具映射，按输出节点口径构造（无 ToolId、自动补排序号）
            if (option.IsBuiltinOutputItem)
            {
                return CreateOutputNode();
            }

            NodeKind kind = option.Category switch
            {
                ToolCategory.InputAdapter => NodeKind.InputAdapter,
                ToolCategory.Algorithm => NodeKind.Algorithm,
                ToolCategory.Correction => NodeKind.Correction,
                // 后处理输出分区的工具落为后处理输出节点
                ToolCategory.Output => NodeKind.PostOutput,
                ToolCategory.Persistence => NodeKind.Persistence,
                _ => NodeKind.Algorithm
            };

            GraphNode node = new()
            {
                Id = GenerateNodeId(),
                Kind = kind,
                Name = GetUniqueNodeName(kind, option.DisplayName),
                ToolId = option.ToolId
            };

            // 默认参数按目录描述符初始化（null 默认值不写入）
            foreach (ToolParameterDescriptor descriptor in ToolParameterCatalog.GetParameters(node.ToolId!))
            {
                if (descriptor.DefaultValue is not null)
                {
                    node.Parameters[descriptor.Key] = descriptor.DefaultValue;
                }
            }
            return node;
        }

        /// <summary>
        /// 构造输出项节点（内置测试项输出：判定轴/判定范围/补偿/分级；自动分配排序号）。
        /// 工具箱条目与拖拽落点共用本构造，落位坐标由调用方给。
        /// </summary>
        private GraphNode CreateOutputNode()
        {
            return new GraphNode
            {
                Id = GenerateNodeId(),
                Kind = NodeKind.Output,
                Name = GetUniqueNodeName(NodeKind.Output, LanguageManager.Instance["ARC_GraphOutputItem"]),
                ToolId = null,
                SortNumber = GetNextOutputSortNumber()
            };
        }

        /// <summary>下一个输出项排序号（现有输出节点最大值 + 1；新建/复制输出项自动排到末尾）</summary>
        private int GetNextOutputSortNumber()
        {
            int max = 0;
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (node.Node.Kind == NodeKind.Output && node.Node.SortNumber > max)
                {
                    max = node.Node.SortNumber;
                }
            }

            return max + 1;
        }

        /// <summary>删除节点（级联清理：入边 + 出边 + 残留引用 + 图级来源；节点与其全部连线算一步）。
        /// 撤销依据：改动前的快照含全量 InputIds，ApplyStructure 回写后经 LoadNodes 重建派生连线，
        /// 因此撤销删除会成对恢复节点 + 入边 + 出边。</summary>
        private void RemoveNode(GraphNodeViewModel? node)
        {
            if (node is null)
            {
                return;
            }

            PushStructure();

            // 清理指向该节点的连线（下游节点 InputIds 同步移除引用）
            List<GraphConnectionViewModel> inbound = [.. Connections.Where(c => ReferenceEquals(c.ToNode, node))];
            foreach (GraphConnectionViewModel connection in inbound)
            {
                connection.ToNode.Node.InputIds.Remove(connection.FromNode.Id);
                connection.Detach();
                Connections.Remove(connection);
            }

            // 出边：本节点作为上游被引用的连线（引擎与校验器都以「下游 InputIds」为边的单一事实源，
            // 漏清会在保存后留下悬空引用，使整图判非法、每个启用输出项都产失败项）
            List<GraphConnectionViewModel> outbound = [.. Connections.Where(c => ReferenceEquals(c.FromNode, node))];
            foreach (GraphConnectionViewModel connection in outbound)
            {
                connection.ToNode.Node.InputIds.Remove(node.Id);
                connection.Detach();
                Connections.Remove(connection);
            }

            // 兜底：任何仍指向本 Id 的引用一并摘掉（历史档案里连线 VM 与 InputIds 可能本就不同步）
            foreach (GraphNodeViewModel other in Nodes)
            {
                if (!ReferenceEquals(other, node))
                {
                    other.Node.InputIds.Remove(node.Id);
                }
            }

            // 图级悬空：被删节点正是总等级来源时自动清空来源（面板三段与工位占位随之回到「不指定」）
            if (string.Equals(Graph.OverallLevelSourceId, node.Id, StringComparison.Ordinal))
            {
                Graph.OverallLevelSourceId = null;
            }

            // 移除节点自身（其 InputIds 入边引用随节点消亡）
            Nodes.Remove(node);
            Graph.Nodes.Remove(node.Node);

            if (ReferenceEquals(SelectedNode, node))
            {
                SelectedNode = null;
            }

            RefreshAllCandidates();
            RefreshValidation();
            RefreshFocusState();   // 删节点会带走一批边，剩余链路可能已不连通，需重算聚焦
            NotifyDirty();
        }

        /// <summary>复制节点（JSON 往返深拷贝 + 名称后缀查重，落位到源节点下方；入边不随副本携带）</summary>
        private void DuplicateNode(GraphNodeViewModel? node)
        {
            if (node is null)
            {
                return;
            }

            string json = ProfileJson.Serialize(node.Node);
            GraphNode copy = ProfileJson.Deserialize<GraphNode>(json) ?? new GraphNode();
            copy.Id = GenerateNodeId();
            // 入边引用不随副本携带：副本不复制上游连线，残留的 InputIds 会形成
            // “幽灵输入”占满输入上限导致无法连线（且保存重载后会被错误渲染为真实连线）
            copy.InputIds.Clear();
            // 复制输出项：分配新排序号（自动落位到现有输出项末尾，避免与源重号）
            if (copy.Kind == NodeKind.Output)
            {
                copy.SortNumber = GetNextOutputSortNumber();
            }
            copy.Name = GetUniqueNodeName(copy.Kind, node.Node.Name + LanguageManager.Instance["ARC_StepCopySuffix"]);
            copy.EditorX = node.Node.EditorX;
            copy.EditorY = node.Node.EditorY + GraphConnectionViewModel.NodeHeight + 46;

            AddNodeInternal(new GraphNodeViewModel(this, copy), selectNode: false);
        }

        /// <summary>新建节点通用收尾：入档、入集合、刷新、选中</summary>
        private void AddNodeInternal(GraphNode node)
        {
            AddNodeInternal(new GraphNodeViewModel(this, node), selectNode: true);
        }

        private void AddNodeInternal(GraphNodeViewModel vm, bool selectNode)
        {
            PushStructure(); // 全部新增入口（菜单/拖落/输出项/复制）合用这一处

            Nodes.Add(vm);
            Graph.Nodes.Add(vm.Node);

            foreach (GraphNodeViewModel node in Nodes)
            {
                node.RevalidateNodeName();
            }
            RefreshValidation();
            if (selectNode)
            {
                SelectedNode = vm;
            }
            NotifyDirty();
        }

        #endregion

        #region 连线操作（View CodeBehind 转发）

        /// <summary>
        /// 尝试连接两节点（from 上游 → to 下游）。
        /// 校验：自连、分区规则、重复边、环检测、输入约束（上游数量 + 输出类型）；
        /// 失败返回本地化失败原因（调用方直接显示）。
        /// </summary>
        /// <param name="fromId">上游节点 Id</param>
        /// <param name="toId">下游节点 Id</param>
        /// <returns>null = 连接成功；非 null = 本地化失败原因</returns>
        public string? TryConnect(string fromId, string toId)
        {
            if (string.Equals(fromId, toId, StringComparison.Ordinal))
            {
                return LanguageManager.Instance["ARC_GraphConnectSelf"];
            }

            GraphNodeViewModel? from = GetNode(fromId);
            GraphNodeViewModel? to = GetNode(toId);
            if (from is null || to is null)
            {
                return LanguageManager.Instance["ARC_GraphConnectRejected"];
            }

            // 分区连线规则（与引擎校验同一规则）
            if (!GraphValidator.IsConnectionAllowed(from.Kind, to.Kind))
            {
                return LanguageManager.Instance["ARC_GraphConnectZone"];
            }

            // 重复边
            if (to.Node.InputIds.Contains(fromId, StringComparer.Ordinal))
            {
                return LanguageManager.Instance["ARC_GraphConnectDuplicate"];
            }

            // 环检测：to 已是 from 的祖先时，加边 from→to 将成环
            if (IsUpstreamOf(from, to.Node.Id))
            {
                return LanguageManager.Instance["ARC_GraphConnectCycle"];
            }

            // 输入约束（输出节点用校验器静态常量，工具节点用工具声明的约束）
            IReadOnlyCollection<DataKind>? allowedKinds;
            int maxUpstreamCount;
            if (to.Kind == NodeKind.Output)
            {
                allowedKinds = GraphValidator.OutputAllowedInputKinds;
                maxUpstreamCount = GraphValidator.OutputMaxInputCount;
            }
            else
            {
                ToolInputConstraint? constraint = to.Node.ToolId is { Length: > 0 } toolId
                    ? GetTool(toolId)?.InputConstraint
                    : null;
                allowedKinds = constraint?.AllowedKinds;
                maxUpstreamCount = constraint?.MaxUpstreamCount ?? 0;
            }

            // 上游数量：本次加边后超过上限
            if (maxUpstreamCount > 0 && to.Node.InputIds.Count + 1 > maxUpstreamCount)
            {
                return string.Format(LanguageManager.Instance["ARC_GraphConnectMaxInput"], maxUpstreamCount);
            }

            // 输入类型：上游输出类型须在允许集合内
            if (allowedKinds is not null)
            {
                DataKind fromKind = NodeTypeInference.InferOutputKind(from.Node, id => GetTool(id), FindGraphNode);
                if (!allowedKinds.Contains(fromKind))
                {
                    string allowedText = string.Join("、", allowedKinds.Select(GraphNodeViewModel.KindText));
                    return string.Format(
                        LanguageManager.Instance["ARC_GraphConnectInputKind"],
                        allowedText,
                        GraphNodeViewModel.KindText(fromKind));
                }
            }

            // 校正节点下游唯一（一个校正工具只能有一个下游节点）
            if (from.Kind == NodeKind.Correction
                && Connections.Any(c => ReferenceEquals(c.FromNode, from)))
            {
                return LanguageManager.Instance["ARC_GraphConnectCorrectionOutput"];
            }

            // 校验已全部通过，失败路径不会走到这里：改动前入栈再接边
            PushStructure();
            to.Node.InputIds.Add(fromId);
            Connections.Add(new GraphConnectionViewModel(from, to));

            to.RefreshCandidates();
            RefreshValidation();
            RefreshFocusState();   // 新边可能把原先断开的上游/下游并入链路，需重算聚焦
            NotifyDirty();
            return null;
        }

        /// <summary>删除连线（下游节点 InputIds 移除引用）</summary>
        private void Disconnect(GraphConnectionViewModel? connection)
        {
            if (connection is null)
            {
                return;
            }

            PushStructure();

            connection.ToNode.Node.InputIds.Remove(connection.FromNode.Id);
            connection.Detach();
            Connections.Remove(connection);

            if (ReferenceEquals(SelectedConnection, connection))
            {
                SelectedConnection = null;
            }

            connection.ToNode.RefreshCandidates();
            RefreshValidation();
            RefreshFocusState();   // 删边后链路断开，链路外的节点/边需重新淡化
            NotifyDirty();
        }

        /// <summary>
        /// 上游输入顺序拖动开始：拍「拖动前」结构快照（首条重排请求调用，后续共用同一份）。
        /// 拖动中的每次换位只改模型不入栈，收尾时整段折算一步（与输出项拖拽排序同一口径）。
        /// </summary>
        internal void BeginInputOrderGesture() => _inputOrderGesture ??= CaptureStructure();

        /// <summary>上游输入顺序拖动取消：作废快照，本次拖拽不留历史</summary>
        internal void CancelInputOrderGesture() => _inputOrderGesture = null;

        /// <summary>
        /// 上游输入顺序拖动结束：与快照比对 InputIds，顺序确有变化才入栈（拖回原位不算一步），
        /// 然后统一刷候选/校验/脏标记 —— 拖动中的每次换位不刷新，避免重建行容器拖慢拖动。
        /// </summary>
        internal void CommitInputOrderGesture(GraphNode node)
        {
            if (_inputOrderGesture is not { } gesture)
            {
                return;
            }

            _inputOrderGesture = null;

            GraphStructureSnapshot.Entry? entry = gesture.Entries.FirstOrDefault(e => ReferenceEquals(e.Node, node));
            if (entry is null || entry.InputIds.SequenceEqual(node.InputIds))
            {
                return;
            }

            _history.Push(gesture);
            RaiseHistoryFlags();

            GetNode(node.Id)?.RefreshCandidates();
            RefreshValidation();
            NotifyDirty();
        }

        /// <summary>
        /// 上游输入顺序实时换位（拖动中每次跨行调用）：只改 InputIds，不入栈、不刷候选与校验。
        /// 顺序决定引擎 context.Inputs（曲线合并的拼接顺序），故必须是模型本身的顺序而非显示层排序。
        /// </summary>
        internal void ApplyInputMove(GraphNode node, int from, int to)
        {
            if (from == to
                || from < 0 || to < 0
                || from >= node.InputIds.Count || to >= node.InputIds.Count)
            {
                return;
            }

            string moved = node.InputIds[from];
            node.InputIds.RemoveAt(from);
            node.InputIds.Insert(to, moved);
        }

        /// <summary>判断 targetId 是否为 node 的祖先（沿 InputIds 逐级上溯，环检测用）</summary>
        private bool IsUpstreamOf(GraphNodeViewModel node, string targetId)
        {
            HashSet<string> visited = new(StringComparer.Ordinal);
            Queue<GraphNodeViewModel> pending = new();
            pending.Enqueue(node);

            while (pending.Count > 0)
            {
                GraphNodeViewModel current = pending.Dequeue();
                foreach (string inputId in current.Node.InputIds)
                {
                    if (!visited.Add(inputId))
                    {
                        continue;
                    }

                    if (string.Equals(inputId, targetId, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    GraphNodeViewModel? upstream = GetNode(inputId);
                    if (upstream is not null)
                    {
                        pending.Enqueue(upstream);
                    }
                }
            }
            return false;
        }

        #endregion

        #region 内部协作（供节点 VM / View 调用）

        /// <summary>按 Id 查节点 VM</summary>
        internal GraphNodeViewModel? GetNode(string id)
        {
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (string.Equals(node.Id, id, StringComparison.Ordinal))
                {
                    return node;
                }
            }
            return null;
        }

        /// <summary>工具注册表（向导生成时用于滤波/算法工具的可用性体检）</summary>
        internal IDataProcessingToolRegistry ToolRegistry => _toolRegistry;

        /// <summary>按 ToolId 查注册表工具实例（空白 ToolId 返回 null）</summary>
        internal IDataProcessingTool? GetTool(string? toolId)
        {
            return string.IsNullOrWhiteSpace(toolId) ? null : _toolRegistry.Get(toolId);
        }

        /// <summary>按节点名查图定义节点（类型推断的节点解析器）</summary>
        private GraphNode? FindGraphNode(string name)
        {
            foreach (GraphNode node in Graph.Nodes)
            {
                if (string.Equals(node.Name, name, StringComparison.Ordinal))
                {
                    return node;
                }
            }
            return null;
        }

        /// <summary>按名推断指定节点的输出类型（编辑时连线约束/端口显示用）</summary>
        internal DataKind InferNodeOutputKind(string nodeName)
        {
            GraphNode? node = FindGraphNode(nodeName);
            return node is not null
                ? NodeTypeInference.InferOutputKind(node, id => GetTool(id), FindGraphNode)
                : DataKind.None;
        }

        /// <summary>节点改名后联动：全量重校验唯一性 + 刷新上游候选 + 重校验图</summary>
        internal void OnNodeNameChanged()
        {
            foreach (GraphNodeViewModel node in Nodes)
            {
                node.RevalidateNodeName();
            }
            RefreshAllCandidates();
            RefreshValidation();
        }

        /// <summary>
        /// 图语义变化（工具切换/参数变更可能改变节点输出类型与输入约束）：
        /// 全量重推断（类型徽章/候选）+ 重校验（连线合法性与动态类型保持同步）
        /// </summary>
        internal void NotifyGraphSemanticsChanged()
        {
            RefreshAllCandidates();
            RefreshValidation();
        }

        /// <summary>刷新全部节点上游候选</summary>
        private void RefreshAllCandidates()
        {
            foreach (GraphNodeViewModel node in Nodes)
            {
                node.RefreshCandidates();
            }
        }

        /// <summary>
        /// 节点名是否与其他「同类型」节点重复（排除自身）。
        /// 名字的作用域是「同一 NodeKind 内唯一」：一个计算项与一个输出项叫同一个名字是合法的
        /// （老档案导入后就是这种情况：计算项保留原名，输出项也叫原名），只有同类型之间才需要区分。
        /// 输出项之间额外要求互不重名——那由 <c>GraphValidator</c> 的测试项名校验保证，与本方法同口径。
        /// </summary>
        internal bool IsNodeNameDuplicate(GraphNodeViewModel source, string name)
        {
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (!ReferenceEquals(node, source)
                    && node.Node.Kind == source.Node.Kind
                    && string.Equals(node.Node.Name, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 实时图校验（含类型输入约束）：图级错误进状态栏列表，节点级错误按 NodeId 分发到对应节点
        /// （标题条「异常」徽标 + 悬浮卡异常行 + 节点编辑窗诊断区）+ 禁用影响提示 + 输出管理绑定刷新
        /// </summary>
        internal void RefreshValidation()
        {
            ValidationErrors.Clear();

            // 错误集合是全量重算的，因此「本轮变干净」的节点也得通知一次，否则徽标会停在旧状态
            HashSet<string> affectedNodeIds = new(StringComparer.Ordinal);
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (node.HasValidationErrors)
                {
                    affectedNodeIds.Add(node.Id);
                }

                node.ClearValidationErrors();
            }

            foreach (GraphValidationError error in GraphValidator.ValidateDetailed(Graph, id => GetTool(id)))
            {
                // 无归属的错误（循环依赖跨多个节点、Id 本身为空/重复）只能留在状态栏：它没有徽标可挂
                GraphNodeViewModel? target = error.NodeId is null ? null : GetNode(error.NodeId);
                if (target is not null)
                {
                    target.AddValidationError(error.Message);
                    affectedNodeIds.Add(error.NodeId!);
                    continue;
                }

                // 图级错误（或归属不到的极端情况）留在状态栏，不让错误静默丢失
                ValidationErrors.Add(error.Message);
            }

            // 只通知受影响行（与 RaiseLevelSourceRow 同一口径），不做无条件全量广播
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (affectedNodeIds.Contains(node.Id))
                {
                    node.RaiseValidationErrorsChanged();
                }
            }

            this.RaisePropertyChanged(nameof(HasValidationErrors));

            DisabledNotices.Clear();
            foreach (string notice in GraphValidator.CollectDisabledNotices(Graph))
            {
                DisabledNotices.Add(notice);
            }
            this.RaisePropertyChanged(nameof(HasDisabledNotices));

            // 本方法已在装载/增删/接断/启停等每个图语义变化点被调用，
            // 输出管理面板的图级绑定在此统一刷新，避免逐个入口各补一处、漏一处就显旧值
            RaiseOutputManageFlags();
        }

        /// <summary>脏状态透传（操作后通知父 VM）</summary>
        internal void NotifyDirty()
        {
            _notifyDirty();
            // 执行语义可能已变化：通知测试预览页做防抖重跑（预览窗口未打开时无订阅者，开销可忽略）
            PipelineChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        #region 布局辅助

        /// <summary>
        /// 新节点落位坐标：按分区泳道列 + 该分区内已有节点数纵向堆叠。
        /// 列坐标为排版常量（步长 276 = 节点宽 216 + 列间空隙 60，与分区数据流顺序一致），
        /// 不影响任何执行/保存语义；拖拽落点与自动整理另有坐标来源。
        /// 后处理输出分区（测试项输出 + 曲线输出）共用一列，曲线输出接在已有输出项之下（与自动整理同口径）。
        /// </summary>
        private (double X, double Y) GetPlacementPosition(NodeKind kind)
        {
            double x = kind switch
            {
                NodeKind.Source => 40,
                NodeKind.InputAdapter => 316,
                NodeKind.Algorithm => 592,
                NodeKind.Correction => 868,
                // 曲线输出与测试项输出同列（1144 泳道已取消，避免新建节点落在输出列之外）
                NodeKind.PostOutput => 1420,
                NodeKind.Output => 1420,
                NodeKind.Persistence => 1696,
                _ => 592
            };

            // 纵向堆叠位：同列共用时先算完测试项输出再排曲线输出，否则两者会叠在同一行
            int stackedCount = kind switch
            {
                NodeKind.Output => Nodes.Count(n => n.Kind == NodeKind.Output),
                NodeKind.PostOutput => Nodes.Count(n => n.Kind is NodeKind.Output or NodeKind.PostOutput),
                _ => Nodes.Count(n => n.Kind == kind)
            };
            double y = 92 + stackedCount * (GraphConnectionViewModel.NodeHeight + 46);
            return (x, y);
        }

        /// <summary>生成节点 Id（"n1"、"n2"…；扫描现有前缀递增）</summary>
        private string GenerateNodeId()
        {
            int max = 0;
            foreach (GraphNodeViewModel node in Nodes)
            {
                if (node.Id.Length > 1
                    && node.Id[0] == 'n'
                    && int.TryParse(node.Id[1..], out int number)
                    && number > max)
                {
                    max = number;
                }
            }
            return $"n{max + 1}";
        }

        /// <summary>节点名查重（同类型内占用时追加序号后缀；不同类型允许同名）</summary>
        private string GetUniqueNodeName(NodeKind kind, string baseName)
        {
            string name = baseName;
            int suffix = 2;
            while (Graph.Nodes.Any(n => n.Kind == kind && string.Equals(n.Name, name, StringComparison.Ordinal)))
            {
                name = $"{baseName}{suffix}";
                suffix++;
            }
            return name;
        }

        #endregion
    }
}
