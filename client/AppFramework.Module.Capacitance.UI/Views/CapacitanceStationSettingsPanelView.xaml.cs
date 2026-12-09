using System.Windows;
using AppFramework.Module.Capacitance.UI.ViewModels;

namespace AppFramework.Module.Capacitance.UI.Views;

/// <summary>共享工位设置视图；增删子站由面板 ViewModel 同步写回配置段。</summary>
public partial class CapacitanceStationSettingsPanelView : System.Windows.Controls.UserControl
{
    public CapacitanceStationSettingsPanelView() => InitializeComponent();

    private void OnAddSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is CapacitanceStationSettingsPanelViewModel viewModel)
        {
            CapacitanceSubStationRowViewModel row = viewModel.AddSubStation();
            SubStationGrid.SelectedItem = row;
            SubStationGrid.ScrollIntoView(row);
        }
    }

    private void OnRemoveSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is CapacitanceStationSettingsPanelViewModel viewModel
            && SubStationGrid.SelectedItem is CapacitanceSubStationRowViewModel row)
            viewModel.RemoveSubStation(row);
    }
}
