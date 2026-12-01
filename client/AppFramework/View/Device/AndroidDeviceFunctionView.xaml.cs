using AppFramework.ViewModels.Device;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Device
{
    /// <summary>Android 设备 ADB 命令页；绑定统一走 ReactiveUI，视图由隐式模板按 DataContext 注入 VM。</summary>
    public partial class AndroidDeviceFunctionView : System.Windows.Controls.UserControl, IViewFor<AndroidDeviceFunctionViewModel>
    {
        private AndroidDeviceFunctionViewModel? _viewModel;

        public AndroidDeviceFunctionViewModel? ViewModel
        {
            get => _viewModel;
            set
            {
                if (ReferenceEquals(_viewModel, value))
                {
                    return;
                }

                _viewModel = value;
                DataContext = value;
            }
        }

        object? IViewFor.ViewModel
        {
            get => ViewModel;
            set => ViewModel = value as AndroidDeviceFunctionViewModel;
        }

        public AndroidDeviceFunctionView()
        {
            InitializeComponent();
            DataContextChanged += (_, e) => ViewModel = e.NewValue as AndroidDeviceFunctionViewModel;

            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.DeviceName, v => v.DeviceNameText.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SerialNumberDisplayText, v => v.SerialNumberText.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.StatusText, v => v.StatusTextBlock.Text)
                    .DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ArgumentsText, v => v.ArgumentsBox.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanEditCommand, v => v.ArgumentsBox.IsEnabled)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanEditCommand, v => v.CommandKindCombo.IsEnabled)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CommandKinds, v => v.CommandKindCombo.ItemsSource)
                    .DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SelectedCommandKind, v => v.CommandKindCombo.SelectedItem)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SendCommand, v => v.SendButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CancelCommand, v => v.CancelButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ClearCommand, v => v.ClearButton)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.StandardOutput, v => v.OutputBox.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.StandardError, v => v.ErrorBox.Text)
                    .DisposeWith(disposables);
            });
        }
    }
}
