using System.Windows;
using AppFramework.Module.InsulationResistance.UI.ViewModels;

namespace AppFramework.Module.InsulationResistance.UI.Views;

/// <summary>共享工位设置视图；增删子站由面板 ViewModel 同步写回配置段。</summary>
public partial class InsulationResistanceStationSettingsPanelView : System.Windows.Controls.UserControl
{
    public InsulationResistanceStationSettingsPanelView() => InitializeComponent();

    private void OnAddSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is InsulationResistanceStationSettingsPanelViewModel viewModel)
        {
            InsulationResistanceSubStationRowViewModel row = viewModel.AddSubStation();
            SubStationGrid.SelectedItem = row;
            SubStationGrid.ScrollIntoView(row);
        }
    }

    private void OnRemoveSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is InsulationResistanceStationSettingsPanelViewModel viewModel
            && SubStationGrid.SelectedItem is InsulationResistanceSubStationRowViewModel row)
            viewModel.RemoveSubStation(row);
    }
}
