// ============================================================================
//  文件：ServoPressProfileSectionEditorView.xaml.cs
//  说明：伺服压机档案段（步序管理页）的后台代码。
//        载入（Load）、写回（Section）、校验与标脏全部由
//        ServoPressProfileSectionEditorViewModel 承担；本类只做两件事：
//          1) 开窗编排 —— 把「双击卡片 / 点修改 / 新增即编辑」三处出口
//             统一转给 ServoPressStepEditorWindow，并以 EditorOpener 注入 VM
//             （VM 不认识窗口类型，弹窗返回 false 时由 VM 回滚新增的步）；
//          2) 语言切换挂钩/除钩 —— 卡片与弹窗里的取词文字由 VM 产出，
//             离开本页必须除钩，避免档案页反复进出泄漏行代理。
//        不参与步序数据读写，避免与 VM 的两份状态漂移。
// ============================================================================

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using AppFramework.Module.ServoPress.UI.ViewModels;
using AppFramework.UI.Controls;
using AppFramework.UI.Converter;
// 本项目同时开了 UseWPF 与 UseWindowsForms（镜像宿主 WinForms 设置）：
// WPF 的 ListBox / UserControl 与 WinForms 同名，必须限定或别名为 WPF 版本。
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using UserControl = System.Windows.Controls.UserControl;

namespace AppFramework.Module.ServoPress.UI.Views
{
    /// <summary>
    /// ServoPressProfileSectionEditorView.xaml 的交互逻辑（档案页「步序管理」卡片流）。
    /// 由宿主档案页 ContentControl 经隐式 DataTemplate 实例化，
    /// DataContext（<c>ServoPressProfileSectionEditorViewModel</c>）由模板注入。
    /// </summary>
    public partial class ServoPressProfileSectionEditorView : UserControl
    {
        /// <summary>构造：仅装配 XAML 组件（开窗委托在 Loaded 时注入）</summary>
        public ServoPressProfileSectionEditorView()
        {
            InitializeComponent();
            // 步序列表面板展开时占满剩余高度，折叠时收缩为标题行高，避免留存空白卡片区域
            BindingOperations.SetBinding(StepListRow, RowDefinition.HeightProperty, new System.Windows.Data.Binding(nameof(CollapsibleSettingCard.IsExpanded))
            {
                Source = StepListCard,
                Converter = new ExpandedToGridLengthConverter(),
            });
        }

        /// <summary>载入：挂语言切换，并把开窗委托交给 VM（新增即编辑、修改、双击共用）</summary>
        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is ServoPressProfileSectionEditorViewModel vm)
            {
                vm.EditorOpener = OpenEditor;
                vm.AttachLanguageListener();
            }
        }

        /// <summary>离开：除语言切换并摘委托（视图与 VM 生命周期不同步，留委托会指向已释放窗口）</summary>
        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is ServoPressProfileSectionEditorViewModel vm)
            {
                vm.DetachLanguageListener();
                vm.EditorOpener = null;
            }
        }

        /// <summary>
        /// 双击卡片 = 打开该步参数编辑弹窗（选中卡片后点「修改」是同一出口）。
        /// WPF 无 MouseLeftButtonDoubleClick 事件，故用 PreviewMouseLeftButtonDown 取 ClickCount==2；
        /// 目标行从被点中的容器 DataContext 取（该事件先于选中发生，读 SelectedItem 会拿到上一次的选中步），
        /// 双击落在卡片外的空白处不开窗。
        /// </summary>
        private void OnEditSelected(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2
                || sender is not ListBox listBox
                || e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            // ContainerFromElement 只往上找当前项容器：落在卡片外的空白处返回 null，不开窗
            if (System.Windows.Controls.ItemsControl.ContainerFromElement(listBox, source)
                is not ListBoxItem { DataContext: ServoPressStepRowViewModel row })
            {
                return;
            }

            OpenEditor(row);
            e.Handled = true;
        }

        /// <summary>
        /// 模态打开步序参数编辑窗：编辑的是工作副本，确定才写回该步。
        /// Owner 取当前主窗，保证弹窗居中于档案页所在屏幕且置顶。
        /// </summary>
        private bool OpenEditor(ServoPressStepRowViewModel row)
        {
            ServoPressStepEditorWindow window = new()
            {
                Owner = Window.GetWindow(this),
            };

            bool confirmed = window.Edit(row);
            if (confirmed)
            {
                // 弹窗写回的是模型本体，卡片摘要需按新值与新显隐位图重算
                row.RefreshDisplay();
            }

            return confirmed;
        }
    }
}
