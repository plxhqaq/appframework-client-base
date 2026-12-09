using System.Windows;
using AppFramework.Module.EcgResistance.UI.ViewModels;

namespace AppFramework.Module.EcgResistance.UI.Views;

/// <summary>共享工位设置视图；增删子站由面板 ViewModel 同步写回配置段。</summary>
public partial class EcgResistanceStationSettingsPanelView : System.Windows.Controls.UserControl
{
    public EcgResistanceStationSettingsPanelView() => InitializeComponent();

    private void OnAddSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is EcgResistanceStationSettingsPanelViewModel viewModel)
        {
            EcgResistanceSubStationRowViewModel row = viewModel.AddSubStation();
            SubStationGrid.SelectedItem = row;
            SubStationGrid.ScrollIntoView(row);
        }
    }

    private void OnRemoveSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is EcgResistanceStationSettingsPanelViewModel viewModel
            && SubStationGrid.SelectedItem is EcgResistanceSubStationRowViewModel row)
            viewModel.RemoveSubStation(row);
    }
}
