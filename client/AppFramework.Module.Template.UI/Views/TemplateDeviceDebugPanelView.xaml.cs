namespace AppFramework.Module.Template.UI.Views
{
    /// <summary>
    /// TemplateDeviceDebugPanelView.xaml 的交互逻辑。
    /// 由宿主统一页经隐式 DataTemplate 实例化，DataContext 为卡片 ViewModel。
    /// 基类全限定 System.Windows.Controls.UserControl：本项目启用 WinForms（镜像宿主），
    /// 若不显式限定会与 System.Windows.Forms.UserControl 产生二义性（CS0104）。
    /// </summary>
    public partial class TemplateDeviceDebugPanelView : System.Windows.Controls.UserControl
    {
        public TemplateDeviceDebugPanelView()
        {
            InitializeComponent();
        }
    }
}
