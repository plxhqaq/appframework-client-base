using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using HandyControl.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// hc:Pagination 页码选中态校正：每次翻页（含页数变化）后，保证「内容 == 当前页号」的页码按钮
    /// 是唯一一个 <c>IsChecked=True</c>，其余页码按钮一律置回 False。
    /// </summary>
    /// <remarks>
    /// 用法：在 hc:Pagination 上挂 <c>controls:PaginationSelectionSync.IsEnabled="True"</c>（AntPagination.xaml
    /// 的隐式样式里已统一挂上，业务页面零改动）。
    /// <para>
    /// 为什么需要（HandyControl 3.6.0-rc2 <c>Pagination.Update()</c> 实证）：
    /// · Update() 每次只把「当前页对应的按钮」<c>IsChecked</c> 置 True，从不清除上一次留下的 True；
    /// · 首页按钮 <c>PART_ButtonFirst</c> / 末页按钮 <c>PART_ButtonLast</c> 是模板直接给出的固定按钮，
    ///   与中间动态页码分属两个 Panel，而 hc 没有给任何页码按钮设 <c>GroupName</c> —— WPF 在 GroupName
    ///   为空时按「同一父容器」划分单选组，于是首页/末页与动态页码不同组，动态页码被选中时不会把
    ///   首页/末页解选。
    /// 表现为：停在第 1 页点「下一页」→ 第 1 页与第 2 页同时高亮；停在最后一页点「上一页」→ 最后两页
    /// 同时高亮（看上去两个页面都被选中）；换页数（新一轮查询 / 改每页条数）后落在原末页的按钮同样会残留。
    /// </para>
    /// <para>
    /// 为什么不改用 GroupName 把三方统一到一个单选组：WPF 的 GroupName 作用域是整个 UI 线程而非窗口，
    /// 写死一个组名后，同一界面再出现第二个 Pagination 就会互相解选；按内容校正选中态不依赖单选组语义，
    /// 且对 hc 内部实现只依赖「页码写进 Content」这一条既有契约。
    /// </para>
    /// 适用边界：只校正选中态，不参与页码计算、不改 hc 的任何属性；未挂本附加属性的 Pagination
    /// 完全保持 hc 原生行为。
    /// </remarks>
    public static class PaginationSelectionSync
    {
        /// <summary>置为 True 后，本 Pagination 每次翻页 / 页数变化都按 PageIndex 校正页码按钮的选中态。</summary>
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(PaginationSelectionSync),
            new PropertyMetadata(false, OnIsEnabledChanged));

        public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

        public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

        // 页数变化（新一轮查询 / 改每页条数）同样会重建页码按钮，也可能留下上一次的选中态，故一并监听
        private static readonly DependencyPropertyDescriptor? MaxPageCountDescriptor =
            DependencyPropertyDescriptor.FromProperty(Pagination.MaxPageCountProperty, typeof(Pagination));

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Pagination pagination) { return; }

            // 先解绑再按新值挂钩：样式被反复应用时不重复订阅
            pagination.PageUpdated -= OnPageUpdated;
            MaxPageCountDescriptor?.RemoveValueChanged(pagination, OnMaxPageCountChanged);
            if (!Equals(e.NewValue, true)) { return; }

            pagination.PageUpdated += OnPageUpdated;
            MaxPageCountDescriptor?.AddValueChanged(pagination, OnMaxPageCountChanged);
        }

        private static void OnPageUpdated(object? sender, HandyControl.Data.FunctionEventArgs<int> e)
        {
            if (sender is Pagination pagination) { Sync(pagination); }
        }

        private static void OnMaxPageCountChanged(object? sender, EventArgs e)
        {
            if (sender is Pagination pagination) { Sync(pagination); }
        }

        /// <summary>把「内容等于当前页号」的页码按钮设为选中，其余页码按钮一律取消选中。</summary>
        private static void Sync(Pagination pagination)
        {
            // 模板还没套上（构造期 Update 已返回、但部件尚未生成）时没有可校正的按钮
            if (pagination.Template is null) { return; }

            int pageIndex = pagination.PageIndex;
            if (pagination.Template.FindName("PART_ButtonFirst", pagination) is RadioButton first) { Apply(first, pageIndex); }
            if (pagination.Template.FindName("PART_PanelMain", pagination) is Panel panel)
            {
                // 动态页码每次 Update 都整体重建，这里按当前面板内容逐个校正
                foreach (object child in panel.Children)
                {
                    if (child is RadioButton pageButton) { Apply(pageButton, pageIndex); }
                }
            }
            if (pagination.Template.FindName("PART_ButtonLast", pagination) is RadioButton last) { Apply(last, pageIndex); }
        }

        private static void Apply(RadioButton button, int pageIndex)
        {
            // 内容解析不出页码的按钮不动：宁可留原样，也不把它误清成未选中
            if (!int.TryParse(button.Content?.ToString(), out int page)) { return; }

            bool shouldCheck = page == pageIndex;
            if (button.IsChecked == shouldCheck) { return; }

            // 置 True 只会落在「内容 == 当前页」的那一个按钮上（hc 已经置过 True），故不会回灌
            // Checked → ControlCommands.Selected → PageIndex，不存在重入循环
            button.IsChecked = shouldCheck;
        }
    }
}
