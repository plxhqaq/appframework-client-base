using System.ComponentModel;
using System.Windows.Media;
using AppFramework.Core.Share.ViewModels;
using AppFramework.View.Archive.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;
using Point = System.Windows.Point;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 图连线 VM：由两端节点的 InputIds 引用派生（编辑器维护，非独立持久化数据）。
    /// 订阅两端节点 EditorX/Y 变化重算贝塞尔几何（起点=源节点右端口，终点=目标节点左端口），
    /// 并跟随 Enabled 变化重算「失效边」观感。
    /// </summary>
    public class GraphConnectionViewModel : ViewModelBase, IGraphCanvasEdge
    {
        /// <summary>节点模板宽度（与公共画布节点卡一致；连线几何、端口、自动整理步长、适应视图包围盒共用）</summary>
        public const double NodeWidth = GraphCanvasMetrics.NodeWidth;

        /// <summary>节点模板高度（与公共画布节点卡一致）</summary>
        public const double NodeHeight = GraphCanvasMetrics.NodeHeight;

        /// <summary>连线源节点（上游）</summary>
        public GraphNodeViewModel FromNode { get; }

        /// <summary>连线目标节点（下游；其 InputIds 含 FromNode.Id）</summary>
        public GraphNodeViewModel ToNode { get; }

        /// <inheritdoc/>
        public string FromNodeId => FromNode.Id;

        /// <inheritdoc/>
        public string ToNodeId => ToNode.Id;

        /// <summary>删除连线命令（转发编辑器；连线右键菜单 Command 绑定用）</summary>
        public ReactiveCommand<GraphConnectionViewModel, RxVoid> DisconnectCommand => FromNode.Owner.DisconnectCommand;

        private PathGeometry _geometry = new();

        /// <summary>连线几何（贝塞尔；节点拖动时重算）</summary>
        public PathGeometry Geometry
        {
            get => _geometry;
            private set => this.RaiseAndSetIfChanged(ref _geometry, value);
        }

        private bool _isSelected;
        /// <summary>连线选中态（点击选中，Delete 键删除）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => this.RaiseAndSetIfChanged(ref _isSelected, value);
        }

        private bool _isFocusChain;
        /// <summary>
        /// 聚焦链路内（两端都在聚焦锚点的整条链路上）：聚焦模式下加粗主色，突出数据流走向。
        /// 由 <see cref="GraphEditorViewModel"/> 统一刷新（聚焦/结构变化时），连线自身不判断连通性。
        /// </summary>
        public bool IsFocusChain
        {
            get => _isFocusChain;
            set => this.RaiseAndSetIfChanged(ref _isFocusChain, value);
        }

        private bool _isFocusDimmed;
        /// <summary>
        /// 聚焦淡化态：聚焦模式下不属于当前链路的连线降不透明度（而不是隐藏）。
        /// 淡化而非隐藏的原因：隐藏会让画布结构“凭空消失”，用户会误以为连线被删了；
        /// 淡化保留上下文，但链外连线不再参与命中（见 <see cref="IsFocusInteractive"/>）——可看不可选，防误删。
        /// </summary>
        public bool IsFocusDimmed
        {
            get => _isFocusDimmed;
            set
            {
                if (_isFocusDimmed == value)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _isFocusDimmed, value);
                // 不能写成 if (this.RaiseAndSetIfChanged(...))：它返回的是新值本身而非“是否变化”，
                // 置回 false 时该 if 不成立，IsFocusInteractive 就收不到通知，
                // 视图侧 IsHitTestVisible 永久停在 false —— 退出聚焦后所有连线都点不中
                this.RaisePropertyChanged(nameof(IsFocusInteractive));
            }
        }

        /// <summary>
        /// 是否参与命中（可点选/右键删除）：聚焦时链外连线只做背景提示，不可选不可删；
        /// 未聚焦时所有连线均为 true。误点一条淡化的连线再按 Delete 会删错连线，故直接在命中层关掉。
        /// </summary>
        public bool IsFocusInteractive => !_isFocusDimmed;

        /// <summary>
        /// 是否关联数据持久化节点的连线（显示为虚线）。
        /// 持久化节点为数据链终点、汇聚多条上游连线，实线易造成视觉杂乱。
        /// </summary>
        public bool IsPersistenceEdge => FromNode.IsPersistence || ToNode.IsPersistence;

        /// <summary>
        /// 是否因端点被禁用而失效的连线（有效图上此路已断开，画布置灰提示）。
        /// 禁用的校正/滤波节点属「不校正/不滤波、数据直通」，它的边仍传数据，不能画成失效边。
        /// 与 <see cref="IsPersistenceEdge"/> 可同时成立，样式靠触发器声明顺序决定最终观感。
        /// </summary>
        public bool IsDisabledEdge =>
            (FromNode.IsDisabled && !FromNode.IsDisabledPassThrough) || (ToNode.IsDisabled && !ToNode.IsDisabledPassThrough);

        /// <summary>
        /// 创建连线 VM（订阅两端节点坐标变化）。
        /// </summary>
        public GraphConnectionViewModel(GraphNodeViewModel fromNode, GraphNodeViewModel toNode)
        {
            FromNode = fromNode ?? throw new ArgumentNullException(nameof(fromNode));
            ToNode = toNode ?? throw new ArgumentNullException(nameof(toNode));

            FromNode.PropertyChanged += OnNodePropertyChanged;
            ToNode.PropertyChanged += OnNodePropertyChanged;

            _geometry = BuildGeometry();
        }

        /// <summary>
        /// 取消两端节点的事件订阅（连线从编辑器移除时调用，防泄漏）。
        /// </summary>
        public void Detach()
        {
            FromNode.PropertyChanged -= OnNodePropertyChanged;
            ToNode.PropertyChanged -= OnNodePropertyChanged;
        }

        private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(GraphNodeViewModel.EditorX) or nameof(GraphNodeViewModel.EditorY))
            {
                Geometry = BuildGeometry();
                return;
            }

            // 既有缺口：启用/禁用切换会改变连线观感（禁用端点的边不再传数据），
            // 不补这一分支就得等到下次拖动才会置灰；禁用校正/滤波节点属直通（数据照流），一并重算
            if (e.PropertyName == nameof(GraphNodeViewModel.Enabled))
            {
                this.RaisePropertyChanged(nameof(IsDisabledEdge));
                this.RaisePropertyChanged(nameof(IsPersistenceEdge));
            }
        }

        /// <summary>
        /// 贝塞尔几何：起点=源节点右端口中点，终点=目标节点左端口中点，
        /// 控制点水平外伸（间距一半、下限 40，近距连线也能保持弧形）。
        /// </summary>
        private PathGeometry BuildGeometry()
        {
            Point start = GraphCanvasMetrics.GetOutputPortPoint(FromNode.EditorX, FromNode.EditorY);
            Point end = GraphCanvasMetrics.GetInputPortPoint(ToNode.EditorX, ToNode.EditorY);
            return GraphCanvasMetrics.BuildConnectionGeometry(start, end);
        }
    }
}
