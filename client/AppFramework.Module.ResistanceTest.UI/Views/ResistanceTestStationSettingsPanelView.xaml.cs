using System.Windows;
using AppFramework.Module.ResistanceTest.UI.ViewModels;

namespace AppFramework.Module.ResistanceTest.UI.Views;

/// <summary>共享工位设置视图；增删子站由面板 ViewModel 同步写回配置段。</summary>
public partial class ResistanceTestStationSettingsPanelView : System.Windows.Controls.UserControl
{
    public ResistanceTestStationSettingsPanelView() => InitializeComponent();

    private void OnAddSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is ResistanceTestStationSettingsPanelViewModel viewModel)
        {
            ResistanceTestSubStationRowViewModel row = viewModel.AddSubStation();
            SubStationGrid.SelectedItem = row;
            SubStationGrid.ScrollIntoView(row);
        }
    }

    private void OnRemoveSubStation(object sender, RoutedEventArgs e)
    {
        if (DataContext is ResistanceTestStationSettingsPanelViewModel viewModel
            && SubStationGrid.SelectedItem is ResistanceTestSubStationRowViewModel row)
            viewModel.RemoveSubStation(row);
    }
}
