using System.Windows;
using AppFramework.ViewModels.Archive;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 节点编辑窗口：画布双击节点弹出的独立大编辑页（每个工具/节点类型一页）。
    /// 数据上下文直接复用 <see cref="GraphNodeViewModel"/> 本体——编辑即写回档案副本，
    /// 脏标记链（NotifyDirty → ArchiveSettingViewModel.IsDirty）与右侧面板行为完全一致，
    /// 因此不设"取消/回滚"，最终由档案页「保存 / 放弃修改」统一裁决。
    /// 单节点可编辑内容有限，不做分区定位导航。
    /// 基类取 <c>HandyControl.Controls.Window</c>（XAML 根元素同步）：避开 GlowWindow 的光晕附属窗口。
    /// </summary>
    public partial class NodeEditorWindow : AppFramework.UI.Controls.AntWindow
    {
        public NodeEditorWindow()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 打开指定节点的编辑页（Owner 由调用方设置；ShowDialog 期间对同一 VM 的编辑实时生效）。
        /// </summary>
        public void ShowFor(GraphNodeViewModel node)
        {
            DataContext = node;
            ShowDialog();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
    }
}
