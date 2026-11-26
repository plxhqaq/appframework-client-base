using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
// 别名：本工程同时 UseWPF + UseWindowsForms，隐式 using 里有同名类型，交互控件判定必须定向到 WPF 控件
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ComboBox = System.Windows.Controls.ComboBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using Slider = System.Windows.Controls.Slider;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;
using Thumb = System.Windows.Controls.Primitives.Thumb;

namespace AppFramework.View.Archive.Controls
{
    /// <summary>
    /// 「点画布外的空白处就收起节点悬浮卡」的唯一判定口径。
    /// <para>
    /// 画布自身的鼠标事件只覆盖画布本身（点画布空白处由 <see cref="GraphCanvasView"/> 在 MouseUp
    /// 里取消选中），落在图表、工具箱、步骤条、输出面板这些画布之外的点击没人处理，节点一直是选中态，
    /// 固定卡片就一直挂着挡视线。修它需要在宿主窗/页面级挂 <c>PreviewMouseDown</c>，而那一层能收到的
    /// 点击远不止「空白处」，直接清选中会连带踩两类坑（逐条见 <see cref="ShouldDismiss"/>）。
    /// </para>
    /// <para>
    /// 编辑页（<c>GraphEditorView</c>）与预览页（<c>GraphPreviewWindow</c>）共用本类：两页的画布是同一个
    /// 控件、悬浮卡是同一套模板，收起行为必须一致，各写一份迟早漂移。
    /// </para>
    /// </summary>
    internal static class CanvasOutsideClick
    {
        /// <summary>
        /// 这颗按键是否应视为「点画布外的空白处」，可以立即收起悬浮卡。
        /// </summary>
        /// <param name="source">事件的 <c>OriginalSource</c>（可为非控件的 <c>Run</c> 等内容元素）</param>
        /// <param name="canvas">画布控件本身：落在它里面一律交还给画布处理</param>
        /// <param name="hostRoot">挂处理器的那棵树根（预览页是本窗，编辑页是宿主窗）</param>
        public static bool ShouldDismiss(object? source, DependencyObject canvas, DependencyObject hostRoot)
        {
            DependencyObject? current = source as DependencyObject;

            // 1) 落在画布里的点击交给画布（它自己决定选中谁 / 取消选中），不在这里抢
            if (IsInside(current, canvas))
            {
                return false;
            }

            // 2) 悬浮卡、下拉、右键菜单等弹出层是独立可视树：虽然路由事件会经 PopupRoot→PlacementTarget
            //    冒到宿主窗，但它的视觉父级止于 PopupRoot。点它属于「在卡片上操作」，不是「点画布外」——
            //    若在这里收选中，卡片会在这颗按键的 MouseUp 之前关掉，按钮刚拿到的鼠标捕获随之丢失，
            //    Click 就不触发了（表象：卡片上的按钮全点不动）。
            if (!IsInside(current, hostRoot))
            {
                return false;
            }

            // 3) 工具条/面板里的按钮、开关、下拉、输入框、滚动条、拖动块：点它们是在操作当前选中的节点，
            //    不是切换浏览对象。若在这里收选中，「聚焦/导出/删除」这类命令执行时已读不到选中节点
            //    （Click 晚于 MouseDown，中间消息队列会空转），点击就表现为「先取消选中、然后什么都没发生」。
            if (IsOnInteractiveControl(current))
            {
                return false;
            }

            // 其余才是真的「点画布外」（图表、步骤提示条、工具箱列表、输出面板及其余空白面）：
            // 立即收起卡片。不能延后——延到 MouseUp 之后同样是「点了按钮才收」的错误顺序
            return true;
        }

        /// <summary>
        /// 按下点向上查找是否落在 <paramref name="ancestor"/> 内部。
        /// 只走视觉树（遇到 <c>PopupRoot</c> 就断，弹出层因此永远判为「不在宿主内容树」），
        /// 内容元素（<c>Run</c> 等）退回逻辑树。
        /// </summary>
        private static bool IsInside(DependencyObject? source, DependencyObject ancestor)
        {
            while (source is not null)
            {
                if (ReferenceEquals(source, ancestor))
                {
                    return true;
                }

                source = ParentOf(source);
            }

            return false;
        }

        /// <summary>
        /// 按下点是否落在「操作型」控件上（按钮/开关/下拉/输入框/滚动条/拖动块）。
        /// 这些控件自带点击或拖拽语义，点它们是在操作已有选中，不能当成「点空白处」把选中清掉。
        /// <para>
        /// 下拉只认 <see cref="ComboBox"/>，不用一刀切的 <c>Selector</c>：列表框（<c>ListBox</c>、<c>ListView</c>
        /// 同为 Selector）在画布页里恰恰是「另选浏览对象」的入口（编辑页左侧工具箱条目、底部输出管理列表），
        /// 把它们算进操作型控件就永远不收起卡片，正是本次要修的现象。
        /// 预览页的图表与参数行用的都是 <c>ItemsControl</c>（不是 Selector），页内 Selector 只有几个
        /// <c>ComboBox</c>，所以本条收窄不影响预览页已验过的行为。
        /// </para>
        /// </summary>
        private static bool IsOnInteractiveControl(DependencyObject? source)
        {
            while (source is not null)
            {
                if (source is ButtonBase or TextBoxBase or PasswordBox or ComboBox or Slider or ScrollBar or Thumb)
                {
                    return true;
                }

                source = ParentOf(source);
            }

            return false;
        }

        /// <summary>
        /// 视觉父级；内容元素（<c>Run</c>、<c>PathFigure</c> 等）没有视觉节点，退回逻辑父级。
        /// 其余类型（<c>PopupRoot</c> 之上的断开点、纯依赖对象）返回 null，循环即止。
        /// </summary>
        private static DependencyObject? ParentOf(DependencyObject source) => source switch
        {
            Visual or Visual3D => VisualTreeHelper.GetParent(source),
            FrameworkContentElement content => content.Parent,
            _ => null,
        };
    }
}
