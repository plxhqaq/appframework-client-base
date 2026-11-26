using AppFramework.Data.Processing.Models;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 画布节点契约：公共画布控件只认这一组成员，不依赖具体节点 VM。
    /// 编辑页用 <see cref="GraphNodeViewModel"/> 实现（可直接编辑坐标与状态），
    /// 预览页用自己的只读包装节点实现（坐标转发、运行态自持），两者的卡片外壳因此完全一致。
    /// </summary>
    /// <remarks>
    /// 坐标只有 getter：预览页与编辑页共用同一份图数据，若允许画布直接写坐标，
    /// 预览页拖动节点就会改掉编辑页布局；需要移动时由画布抛 <c>NodeMoved</c>，由页面自己决定是否写回。
    /// </remarks>
    public interface IGraphCanvasNode
    {
        /// <summary>节点稳定 Id（连线端点、结果映射、命中回写都用它）</summary>
        string Id { get; }

        /// <summary>节点分区（决定标题条配色与端口）</summary>
        NodeKind Kind { get; }

        /// <summary>节点名称（标题条正文）</summary>
        string Name { get; }

        /// <summary>副标题（工具名/数据源键等）</summary>
        string SubtitleText { get; }

        /// <summary>分区显示名（卡片右下角）</summary>
        string KindDisplayText { get; }

        /// <summary>排序号文本（输出节点徽章）</summary>
        string SortNumberText { get; }

        /// <summary>状态灯四态来源</summary>
        GraphNodeStatus Status { get; }

        /// <summary>是否启用（禁用时卡片降不透明度）</summary>
        bool Enabled { get; }

        /// <summary>是否输出节点（排序号徽章与判定参数的可见性依据）</summary>
        bool IsOutput { get; }

        /// <summary>是否有图校验错误（红描边 + 异常徽章）</summary>
        bool IsInvalid { get; }

        /// <summary>校正是否过期（红描边）</summary>
        bool IsCorrectionExpired { get; }

        /// <summary>是否显示「已隐藏」徽章</summary>
        bool ShowHiddenBadge { get; }

        /// <summary>是否绘制左输入端口</summary>
        bool HasInputPort { get; }

        /// <summary>是否绘制右输出端口</summary>
        bool HasOutputPort { get; }

        /// <summary>画布逻辑坐标 X</summary>
        double EditorX { get; }

        /// <summary>画布逻辑坐标 Y</summary>
        double EditorY { get; }

        /// <summary>是否选中（画布点选写回）</summary>
        bool IsSelected { get; set; }

        /// <summary>是否聚焦锚点（主色描边）</summary>
        bool IsFocusAnchor { get; }

        /// <summary>聚焦淡化态（链路外降不透明度）</summary>
        bool IsFocusDimmed { get; set; }

        /// <summary>拖动中（悬浮卡暂时隐退）</summary>
        bool IsDragging { get; set; }

        /// <summary>节点编辑大窗是否开着（悬浮卡完全隐退）</summary>
        bool IsEditorOpen { get; }

        /// <summary>宿主窗是否前台激活（失活时悬浮卡隐退，避免独立 HWND 遮住其它应用）</summary>
        bool IsWindowActive { get; }
    }
}
