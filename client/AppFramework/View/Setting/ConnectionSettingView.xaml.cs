using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Setting
{
    /// <summary>
    /// ConnectionSettingView.xaml 的交互逻辑
    /// </summary>
    public partial class ConnectionSettingView : IViewFor<ConnectionSettingViewModel>
    {
        private ConnectionSettingViewModel? _viewModel;
        public ConnectionSettingViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as ConnectionSettingViewModel; }

        public ConnectionSettingView(ConnectionSettingViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            // G8-5：本位为“只迁安全子集、风险项就地保留”页——整页为纯平铺 TwoWay 表单（无嵌套子对象路径）。
            // 已迁：底部功能栏（命令/可用性/按钮态）+ 全部输入控件内容绑定（CheckBox/TextBox/NumericUpDown/Slider/ToggleButton）。
            // 有意保留 XAML：① 3× ComboBox（ItemsSource 绑 static AvailableDatabaseTypes/AvailableQosLevels、SelectedItem↔enum/int 的 object DP 装箱 null 风险，同 DataManagement 只用 SelectedIndex 的规避）；
            // ② 全部 Visibility={Binding}（含不 raise 的 Show*CacheDirectory 计算属性、纯展示 Label / TextBlock）；③ 各 x:Static 标签。
            this.WhenActivated(disposables =>
            {
                // —— 底部功能栏：3 命令 + 3 可用性（OAPH）+ 1 自定义 DP 双向 ——
                this.BindCommand(ViewModel, vm => vm.ResetToDefaultCommand, view => view.ResetToDefaultButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ResetCommand, view => view.ResetButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveCommand, view => view.SaveButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanReset, view => view.ResetToDefaultButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanReset, view => view.ResetButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanSave, view => view.SaveButton.IsEnabled).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ButtonState, view => view.SaveButton.SaveButtonState).DisposeWith(disposables);

                // —— Tab1 通用设置：上传总开关 + 设备名称（MES/IoT/内部线体/MQTT 两通道）+ 数据库连接串 ——
                this.Bind(ViewModel, vm => vm.EnableResultUpload, view => view.EnableResultUploadSwitch.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesDeviceName, view => view.MesDeviceNameBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTDeviceName, view => view.IoTDeviceNameBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DataSendDeviceName, view => view.DataSendDeviceNameBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttStandardDeviceId, view => view.MqttStandardDeviceIdBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttDongliDeviceId, view => view.MqttDongliDeviceIdBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DatabaseConnectionString, view => view.DatabaseConnectionStringBox.Text).DisposeWith(disposables);

                // —— Tab2 校验接口：MES 序列号校验 ——
                this.Bind(ViewModel, vm => vm.MesTestPermitEnabled, view => view.MesTestPermitEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesTestPermitUrl, view => view.MesTestPermitUrlBox.Text).DisposeWith(disposables);

                // —— Tab3 上传接口（MES / IoT / 数采）：复选框 bool 平铺双向 ——
                this.Bind(ViewModel, vm => vm.MesSendValuesEnabled, view => view.MesSendValuesEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesSendValuesEnableDiskCache, view => view.MesSendValuesEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesSendValuesAsyncUpload, view => view.MesSendValuesAsyncUploadCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesTestUploadEnabled, view => view.MesTestUploadEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesTestUploadEnableDiskCache, view => view.MesTestUploadEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesTestUploadAsyncUpload, view => view.MesTestUploadAsyncUploadCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesRelayEnabled, view => view.MesRelayEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesRelayStartworkCheckEnabled, view => view.MesRelayStartworkCheckEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesRelayFinishworkEnabled, view => view.MesRelayFinishworkEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTMonitorEnabled, view => view.IoTMonitorEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTDataCollectEnabled, view => view.IoTDataCollectEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTDataCollectEnableDiskCache, view => view.IoTDataCollectEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTDataCollectAsyncUpload, view => view.IoTDataCollectAsyncUploadCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DataSendEnabled, view => view.DataSendEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DataSendEnableDiskCache, view => view.DataSendEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                // —— Tab3 文本 string 平铺双向（设备名称已上移 Tab1 通用设置）——
                this.Bind(ViewModel, vm => vm.MesSendValuesUrl, view => view.MesSendValuesUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesTokenUrl, view => view.MesTokenUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesClientId, view => view.MesClientIdBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesClientSecret, view => view.MesClientSecretBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesAppId, view => view.MesAppIdBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesSendValuesCacheDirectory, view => view.MesSendValuesCacheDirectoryBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesTestUploadUrl, view => view.MesTestUploadUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesTestUploadCacheDirectory, view => view.MesTestUploadCacheDirectoryBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesRelayUrl, view => view.MesRelayUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesRelayLineCode, view => view.MesRelayLineCodeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesRelayWorkStationCode, view => view.MesRelayWorkStationCodeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTMonitorUrl, view => view.IoTMonitorUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTDataCollectUrl, view => view.IoTDataCollectUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTDataCollectCacheDirectory, view => view.IoTDataCollectCacheDirectoryBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DataSendUrl, view => view.DataSendUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DataSendTokenUrl, view => view.DataSendTokenUrlBox.Text).DisposeWith(disposables);
                // —— Tab3 数值 int↔double 带转换（NumericUpDown.Value DP 为 double）+ Slider 镜像 ——
                this.Bind(ViewModel, vm => vm.MesTimeoutSeconds, view => view.MesTimeoutSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MesRelayTimeoutSeconds, view => view.MesRelayTimeoutBox.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTTimeoutSeconds, view => view.IoTTimeoutSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTMonitorIntervalSeconds, view => view.IoTMonitorIntervalSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IoTMonitorIntervalSeconds, view => view.IoTMonitorIntervalSecondsSlider.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DataSendTimeoutSeconds, view => view.DataSendTimeoutSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);

                // —— Tab4 Mqtt 上传 ——
                this.Bind(ViewModel, vm => vm.MqttBrokerIp, view => view.MqttBrokerIpBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttUsername, view => view.MqttUsernameBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttPassword, view => view.MqttPasswordBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttCacheDirectory, view => view.MqttCacheDirectoryBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttStandardDeviceType, view => view.MqttStandardDeviceTypeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttStandardStationCode, view => view.MqttStandardStationCodeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttStandardTopic, view => view.MqttStandardTopicBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttDongliDeviceType, view => view.MqttDongliDeviceTypeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttDongliStationCode, view => view.MqttDongliStationCodeBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttDongliTopic, view => view.MqttDongliTopicBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttEnableDiskCache, view => view.MqttEnableDiskCacheCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttStandardEnabled, view => view.MqttStandardEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttStandardRetained, view => view.MqttStandardRetainedCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttDongliEnabled, view => view.MqttDongliEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttDongliRetained, view => view.MqttDongliRetainedCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttPort, view => view.MqttPortUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttConnectTimeoutSeconds, view => view.MqttConnectTimeoutSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttReconnectIntervalSeconds, view => view.MqttReconnectIntervalSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MqttKeepAliveSeconds, view => view.MqttKeepAliveSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);

                // —— Tab6 服务器连接（ST-11）——
                this.Bind(ViewModel, vm => vm.ServerEnabled, view => view.ServerEnabledCheck.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ServerBaseUrl, view => view.ServerBaseUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ServerHubUrl, view => view.ServerHubUrlBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ServerDeviceDisplayName, view => view.ServerDeviceNameBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ServerProductKey, view => view.ServerProductKeyBox.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ServerRuntimeIdentifier, view => view.ServerRuntimeIdentifierBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ServerAppKey, view => view.ServerAppKeyBox.Text).DisposeWith(disposables);
                // HC PasswordBox 的 Password 是普通 CLR 属性（无变更通知），双向绑定会被截断；
                // IsSafeEnabled=False 下用其 UnsafePassword DP：模板内 PasswordChanged 会同步回该 DP。
                this.Bind(ViewModel, vm => vm.ServerApiKey, view => view.ServerApiKeyBox.UnsafePassword).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanRevealServerApiKey, view => view.ServerApiKeyBox.ShowEyeButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ServerHeartbeatSeconds, view => view.ServerHeartbeatSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ServerReconnectSeconds, view => view.ServerReconnectSecondsUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
            });
        }
    }
}
