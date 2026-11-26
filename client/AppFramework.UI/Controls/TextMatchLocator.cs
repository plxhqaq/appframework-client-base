using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 页面内文本定位 helper：在给定视觉树根里把「文本包含关键词」的可见元素**全部**找出来，按视觉顺序返回列表。
    /// 找到谁归本类，滚动、标记、逐条走位、跨页都归 <see cref="SearchMatchMarkLayer"/>。
    ///
    /// 为什么是"搜索时按需遍历视觉树"，而不是给各页可搜元素打附加属性 / 建全局索引：
    /// 后者要改几十处 XAML 与多个文案键，且新增页面必须记得登记，漏登记就是静默缺陷；
    /// 本类零页面侵入，代价是只能在目标页已经 realized 之后去找，且找不到时返回空表
    /// —— 空表等于"这一页此刻没有可定位的命中"，是可接受结果而不是错误，因此调用方一律静默、不弹提示。
    ///
    /// 已知边界（写清楚，别当 bug 查）：
    /// · DataGrid / 虚拟化 ListBox 里未行化的行没有可视元素，遍历不到；不做"先滚到底再找"（会把用户的滚动位置搞乱）；
    /// · 本类不碰目标元素的任何属性（旧版在这儿写 Background 局部值做高亮，已废弃：
    ///   一是还原时机依赖定时器，页面先被换掉就会永久留色；二是整块刷底看起来像被选中，不如在旁边画个环显眼）；
    /// · 只收 TextBlock / 字符串 Content 的 Label，且命中即不下钻（见 IsMatch 处注释），因此不会一处文本数两条；
    /// · 与"只找第一个"的老版本相比预算放宽到 <see cref="VisitBudget"/>，同时用 <see cref="MaxMatches"/> 封顶：
    ///   收集要走完一棵树，没有上限的话超大页面会把一次输入变成新的卡顿源（先到先停，多余的不收）。
    /// · 视口外/被祖先 ScrollViewer 裁掉的命中不再收入（见 IsWithinRoot），否则会踩"环画在数据链画布空白处"的老坑：
    ///   Canvas 上的节点即使被 ScrollViewer 裁掉，IsVisible 依旧为 true，只判 IsVisible 会把用户看不到的位置也标出来。
    /// </summary>
    public static class TextMatchLocator
    {
        /// <summary>遍历元素数预算：够覆盖一页常规控件量并支持走完一棵树，同时给极端大页面封顶</summary>
        private const int VisitBudget = 4000;

        /// <summary>命中数上限：切换区显示的是"当前第几条/共几条"，两百条已经翻不到头，再多只增加遍历成本</summary>
        private const int MaxMatches = 200;

        /// <summary>
        /// 收集 <paramref name="root"/> 这棵视觉树里全部可见的命中文本元素（按视觉顺序）。
        /// 关键词为空、根为 null、预算耗尽都会正常返回（可能为空表），不抛、不需要调用方兜异常。
        /// </summary>
        public static IReadOnlyList<FrameworkElement> CollectMatches(DependencyObject? root, string? keyword)
        {
            List<FrameworkElement> matches = [];
            if (root is null)
            {
                return matches;
            }

            string text = (keyword ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return matches;
            }

            // 搜索根的可视矩形（ContentControl 或上层容器）：后续要拿它过滤掉被祖先 ScrollViewer/Canvas 裁掉、
            // 或 zoom/pan 后跑到屏幕外的命中。未布局（老版本：刚导航完那一帧）时当作"不限"，
            // 不因此丢弃命中（下面 IsWithinRoot 会自动跳过）。
            double rootWidth = root is FrameworkElement rf ? rf.ActualWidth : 0;
            double rootHeight = root is FrameworkElement rf2 ? rf2.ActualHeight : 0;
            bool rootBounded = rootWidth > 0 && rootHeight > 0;
            Visual? rootVisual = root as Visual;

            int budget = VisitBudget;
            Visit(root);
            return matches;

            void Visit(DependencyObject current)
            {
                int children = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < children; i++)
                {
                    if (--budget <= 0 || matches.Count >= MaxMatches)
                    {
                        return;
                    }

                    DependencyObject child = VisualTreeHelper.GetChild(current, i);
                    if (child is not FrameworkElement element)
                    {
                        continue;
                    }

                    if (IsMatch(element, text))
                    {
                        // 命中就不下钻（避免 Label 内部 TextBlock 重复数一条）；
                        // 但“是否写入结果集”额外看可视性，防止环画在被祖先裁掉的空白处。
                        // 两道过滤：
                        //   ・IsWithinRoot：处理被祖先 ScrollViewer/Canvas 裁到搜索根矩形外的情况；
                        //   ・IsEffectivelyOpaque：处理“面板自身 Opacity=0 但子项 Visibility=Visible”
                        //     的隐藏子树（典型如 GraphEditorView 的输出管理面板：开合动画靠 Opacity 承担显隐，
                        //     关闭时子项仍在视觉树里，IsVisible=true 且尺寸非零）。
                        if ((!rootBounded || rootVisual is null || IsWithinRoot(element, rootVisual, rootWidth, rootHeight))
                            && IsEffectivelyOpaque(element, root))
                        {
                            matches.Add(element);
                        }
                    }
                    else
                    {
                        Visit(child);
                    }
                }
            }
        }

        /// <summary>
        /// 只看文本内容本身：TextBlock 取 Text，Label 取字符串 Content；不可见/零宽元素直接跳过。
        /// 命中后调用方不再下钻：Label 的字符串内容在模板里正是渲染成一个内部 TextBlock，
        /// 两边都收会让同一句文案在切换区里数出两条。
        /// </summary>
        private static bool IsMatch(FrameworkElement element, string keyword)
        {
            string? candidate = element switch
            {
                TextBlock textBlock => textBlock.Text,
                Label label => label.Content as string,
                _ => null,
            };

            if (string.IsNullOrEmpty(candidate))
            {
                return false;
            }

            // 只包含空白字符的文本（例如模板占位、换行符）不当命中：
            // 数据链画布上存在"内容只有空白但 ActualWidth>0"的隐藏 TextBlock，不滤就会把环画在看起来空白的地方。
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            return element.IsVisible && element.ActualWidth > 0
                && candidate.IndexOf(keyword, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        /// <summary>
        /// 元素相对搜索根的变换矩形，与根的可视矩形 [0,0,rootW,rootH] 的非退化交集才算“看得到”。
        /// Eps 取 1px，把“刚好贴到边缘”的也排除，否则环一开始就会射到屏幕外。变换失败（不同树/NaN）
        /// 不删命中，回到旧行为交给 Place/LayoutUpdated 重试。
        /// </summary>
        private static bool IsWithinRoot(FrameworkElement element, Visual root, double rootWidth, double rootHeight)
        {
            try
            {
                Rect bounds = element.TransformToVisual(root)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        
                if (double.IsNaN(bounds.X) || double.IsNaN(bounds.Y)
                    || double.IsNaN(bounds.Width) || double.IsNaN(bounds.Height))
                {
                    return true;
                }
        
                const double Eps = 1.0;
                return bounds.Right >= Eps
                    && bounds.Bottom >= Eps
                    && bounds.X <= rootWidth - Eps
                    && bounds.Y <= rootHeight - Eps;
            }
            catch (Exception)
            {
                // 变换失败（不在同一棵视觉树等）：不删命中，交给下游 Place 自己处理
                return true;
            }
        }
        
        /// <summary>
        /// 祖先链上任何一档 Opacity 接近于零（默认阈值 0.02）就当“用户看不到”，不收入命中。
        /// WPF 的 UIElement.IsVisible 不反映 Opacity，Opacity=0 子树仍报 Visible；面板如
        /// GraphEditorView 输出管理、CurveViewer 侧栏、开合动画中间帧等都靠这条兼顾。
        /// 往上走到 root 就停（root 自己也要写进入乘式，因为搜索根可能整体淡出），
        /// 再往上到窗口壳层就不看了。任何一环 TransformToRoot/GetParent 抛异常都不删命中，
        /// 守“宁可漏删不可误删”原则。
        /// </summary>
        private static bool IsEffectivelyOpaque(FrameworkElement element, DependencyObject root)
        {
            const double OpaqueThreshold = 0.02;
        
            DependencyObject? current = element;
            while (current is not null)
            {
                if (current is UIElement ui && ui.Opacity < OpaqueThreshold)
                {
                    return false;
                }
        
                if (ReferenceEquals(current, root))
                {
                    break;
                }
        
                current = SafeGetParent(current);
            }
        
            return true;
        }
        
        private static DependencyObject? SafeGetParent(DependencyObject current)
        {
            try
            {
                // 优先走视觉树（确保能碰到面板宿主 Border、ContentPresenter 等模板内部件）；
                // 视觉树上不到Parent时回退逻辑树（避免虚拟化列/行元素拿不到宿主）。
                return VisualTreeHelper.GetParent(current);
            }
            catch (Exception)
            {
                return LogicalTreeHelper.GetParent(current);
            }
        }
    }
}
