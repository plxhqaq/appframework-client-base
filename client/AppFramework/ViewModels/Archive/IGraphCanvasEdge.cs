using System.Windows.Media;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 画布连线契约：公共画布控件只读几何与观感标志，不关心连线由哪个 VM 产出。
    /// 几何由连线自身维护（两端节点坐标变化时重算），画布只负责渲染与点选。
    /// </summary>
    public interface IGraphCanvasEdge
    {
        /// <summary>源节点 Id（上游）</summary>
        string FromNodeId { get; }

        /// <summary>目标节点 Id（下游）</summary>
        string ToNodeId { get; }

        /// <summary>连线几何（贝塞尔；端点坐标变化时重算并通知）</summary>
        PathGeometry Geometry { get; }

        /// <summary>端点是否被禁用（置灰虚线）</summary>
        bool IsDisabledEdge { get; }

        /// <summary>是否关联数据持久化节点（细虚线）</summary>
        bool IsPersistenceEdge { get; }

        /// <summary>是否属于聚焦链路（主色加粗）</summary>
        bool IsFocusChain { get; set; }

        /// <summary>是否被聚焦淡化（链路外降不透明度）</summary>
        bool IsFocusDimmed { get; set; }

        /// <summary>是否参与命中（淡化连线可看不可点，防误删）</summary>
        bool IsFocusInteractive { get; }

        /// <summary>是否选中（选中变红）</summary>
        bool IsSelected { get; set; }
    }
}
