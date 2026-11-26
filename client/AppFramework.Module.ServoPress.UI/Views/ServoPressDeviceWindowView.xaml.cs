namespace AppFramework.Module.ServoPress.UI.Views
{
    /// <summary>
    /// 伺服压机通用功能页视图（隐式 DataTemplate 承载于 ServoPressModuleResourceDictionary）。
    /// 动态读写声明地址表：聚合引用本压机的工位，1s 定时按类型读刷新、按类型写回。
    /// </summary>
    public partial class ServoPressDeviceWindowView : System.Windows.Controls.UserControl
    {
        public ServoPressDeviceWindowView()
        {
            InitializeComponent();
        }
    }
}
