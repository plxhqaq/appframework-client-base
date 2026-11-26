using AppFramework.Module.InternalResistance.UI.ViewModels;

namespace AppFramework.Module.InternalResistance.UI.Views;

/// <summary>
/// InternalResistanceDebugPanelView.xaml 的交互逻辑（内腔电阻工位调试卡片）。
/// 由宿主统一调试页经隐式 DataTemplate 实例化，DataContext 为
/// <see cref="InternalResistanceDebugPanelViewModel"/>；响应回显追加时自动滚动到底部。
/// </summary>
public partial class InternalResistanceDebugPanelView : System.Windows.Controls.UserControl
{
    public InternalResistanceDebugPanelView()
    {
        InitializeComponent();
    }

    /// <summary>响应回显变更（追加/更新）时滚动到底部，保证最新一行可见</summary>
    private void OnResponseTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => ResponseBox.ScrollToEnd();
}
