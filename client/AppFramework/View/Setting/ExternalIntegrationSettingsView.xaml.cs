using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Setting
{
    /// <summary>
    /// ExternalIntegrationSettingsView.xaml 的交互逻辑。
    /// 底部命令与迁入控件的绑定都落在共用的 ConnectionSettingViewModel 单例上（嵌套 Settings 路径），
    /// 页面自身只负责端点导航与分区，不拥有保存逻辑。
    /// </summary>
    public partial class ExternalIntegrationSettingsView : IViewFor<ExternalIntegrationSettingsViewModel>
    {
        private ExternalIntegrationSettingsViewModel? _viewModel;
        public ExternalIntegrationSettingsViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as ExternalIntegrationSettingsViewModel; }

        public ExternalIntegrationSettingsView(ExternalIntegrationSettingsViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;
            this.WhenActivated(disposables =>
            {
                // 底部功能栏：命令/可用性/按钮态委托共用设置 VM
                this.BindCommand(ViewModel, vm => vm.Settings.ResetToDefaultCommand, view => view.ResetToDefaultButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.Settings.ResetCommand, view => view.ResetButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.Settings.SaveCommand, view => view.SaveButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Settings.CanReset, view => view.ResetToDefaultButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Settings.CanReset, view => view.ResetButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Settings.CanSave, view => view.SaveButton.IsEnabled).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.ButtonState, view => view.SaveButton.SaveButtonState).DisposeWith(disposables);

                // —— 迁入卡片的输入控件（与连接设置页原绑定一致，路径改经 Settings）——
                this.Bind(ViewModel, vm => vm.Settings.MesSendValuesEnabled, view => view.MesSendValuesEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesSendValuesEnableDiskCache, view => view.MesSendValuesEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesSendValuesAsyncUpload, view => view.MesSendValuesAsyncUploadCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesTestUploadEnabled, view => view.MesTestUploadEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesTestUploadEnableDiskCache, view => view.MesTestUploadEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesTestUploadAsyncUpload, view => view.MesTestUploadAsyncUploadCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesRelayEnabled, view => view.MesRelayEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesRelayStartworkCheckEnabled, view => view.MesRelayStartworkCheckEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesRelayFinishworkEnabled, view => view.MesRelayFinishworkEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTMonitorEnabled, view => view.IoTMonitorEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTDataCollectEnabled, view => view.IoTDataCollectEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTDataCollectEnableDiskCache, view => view.IoTDataCollectEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTDataCollectAsyncUpload, view => view.IoTDataCollectAsyncUploadCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.DataSendEnabled, view => view.DataSendEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.DataSendEnableDiskCache, view => view.DataSendEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);

                this.Bind(ViewModel, vm => vm.Settings.MesSendValuesUrl, view => view.MesSendValuesUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesTokenUrl, view => view.MesTokenUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesClientId, view => view.MesClientIdBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesClientSecret, view => view.MesClientSecretBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesAppId, view => view.MesAppIdBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesSendValuesCacheDirectory, view => view.MesSendValuesCacheDirectoryBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesTestUploadUrl, view => view.MesTestUploadUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesTestUploadCacheDirectory, view => view.MesTestUploadCacheDirectoryBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesRelayUrl, view => view.MesRelayUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesRelayLineCode, view => view.MesRelayLineCodeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesRelayWorkStationCode, view => view.MesRelayWorkStationCodeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTMonitorUrl, view => view.IoTMonitorUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTDataCollectUrl, view => view.IoTDataCollectUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTDataCollectCacheDirectory, view => view.IoTDataCollectCacheDirectoryBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.DataSendUrl, view => view.DataSendUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.DataSendTokenUrl, view => view.DataSendTokenUrlBox.Text).DisposeWith(disposables);

                this.Bind(ViewModel, vm => vm.Settings.MesTimeoutSeconds, view => view.MesTimeoutSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.MesRelayTimeoutSeconds, view => view.MesRelayTimeoutBox.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTTimeoutSeconds, view => view.IoTTimeoutSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTMonitorIntervalSeconds, view => view.IoTMonitorIntervalSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.IoTMonitorIntervalSeconds, view => view.IoTMonitorIntervalSecondsSlider.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Settings.DataSendTimeoutSeconds, view => view.DataSendTimeoutSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
            });
        }
    }
}
