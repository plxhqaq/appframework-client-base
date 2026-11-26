using System.ComponentModel;
using AppFramework.Core.Share.ViewModels;
using ReactiveUI;
// 别名：WinForms 隐式 using 也引入 System.Drawing，几何类型必须显式定向到 WPF 媒体类型
using PathGeometry = System.Windows.Media.PathGeometry;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 测试预览页的画布连线：包装 <see cref="GraphConnectionViewModel"/>（同一份图副本的连接）。
    /// </summary>
    /// <remarks>
    /// 端点 Id、几何与两个样式判据（端点禁用 / 关联持久化）只读转发 —— 几何由连线自身按端点坐标维护，
    /// 预览页因此不必另造一套连线算法也能正确连接；
    /// 聚焦链路与淡化则用自有字段：预览窗与编辑页并存时，写回连线 VM 会把聚焦观感串到编辑页画布。
    /// 预览页不删连线，故淡化连线仍可命中（点选后聚焦对应上游节点即可看清关系）。
    /// </remarks>
    public sealed class PreviewConnectionViewModel : ViewModelBase, IGraphCanvasEdge, IDisposable
    {
        private readonly GraphConnectionViewModel _connection;
        private bool _isFocusChain;
        private bool _isFocusDimmed;
        private bool _isSelected;

        /// <summary>
        /// 包装一条画布连线。
        /// </summary>
        /// <param name="connection">画布连线 VM（图副本内的实例）</param>
        public PreviewConnectionViewModel(GraphConnectionViewModel connection)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _connection.PropertyChanged += OnConnectionPropertyChanged;
        }

        /// <summary>原始连线 VM（取端点对象等需要）</summary>
        public GraphConnectionViewModel Connection => _connection;

        /// <summary>源节点 Id（上游）</summary>
        public string FromNodeId => _connection.FromNodeId;

        /// <summary>目标节点 Id（下游）</summary>
        public string ToNodeId => _connection.ToNodeId;

        /// <summary>连线几何（贝塞尔；端点坐标变化时由连线自身重算并通知）</summary>
        public PathGeometry Geometry => _connection.Geometry;

        /// <summary>端点是否被禁用（置灰虚线）</summary>
        public bool IsDisabledEdge => _connection.IsDisabledEdge;

        /// <summary>是否关联数据持久化节点（细虚线）</summary>
        public bool IsPersistenceEdge => _connection.IsPersistenceEdge;

        /// <summary>是否属于聚焦链路（主色加粗）</summary>
        public bool IsFocusChain
        {
            get => _isFocusChain;
            set => this.RaiseAndSetIfChanged(ref _isFocusChain, value);
        }

        /// <summary>是否被聚焦淡化（链路外降不透明度）</summary>
        public bool IsFocusDimmed
        {
            get => _isFocusDimmed;
            set => this.RaiseAndSetIfChanged(ref _isFocusDimmed, value);
        }

        /// <summary>是否参与命中（预览页不提供删除，淡化连线仍可点）</summary>
        public bool IsFocusInteractive => true;

        /// <summary>是否选中（选中变红）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => this.RaiseAndSetIfChanged(ref _isSelected, value);
        }

        /// <summary>连线自身变化（端点坐标 → 几何重算、端点禁用态）翻成自身的通知</summary>
        private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(GraphConnectionViewModel.Geometry):
                    this.RaisePropertyChanged(nameof(Geometry));
                    break;
                case nameof(GraphConnectionViewModel.IsDisabledEdge):
                    this.RaisePropertyChanged(nameof(IsDisabledEdge));
                    break;
                case nameof(GraphConnectionViewModel.IsPersistenceEdge):
                    this.RaisePropertyChanged(nameof(IsPersistenceEdge));
                    break;
            }
        }

        /// <summary>解绑连线事件（预览窗关闭时调用）</summary>
        public void Dispose() => _connection.PropertyChanged -= OnConnectionPropertyChanged;
    }
}
