using System.Collections.ObjectModel;
using System.Windows;
using AppFramework.Communication.Mqtt;
using AppFramework.Communication.Upload.UploadRetry;
using AppFramework.Communication.Server;
using AppFramework.Communication.WebApi.DataSend;
using AppFramework.Communication.WebApi.IoT;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Utils;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Module.Integration;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>MES 中转站单个测试类型的可编辑端点；ModuleId 不可编辑。</summary>
    public sealed class MesRelayTypeEndpointViewModel : ViewModelBase
    {
        private readonly Action _configurationChanged;

        public MesRelayTypeEndpointViewModel(
            string moduleId,
            Action? configurationChanged = null,
            string? displayName = null)
        {
            if (string.IsNullOrWhiteSpace(moduleId))
            {
                throw new ArgumentException("MES 中转站模块标识不能为空。", nameof(moduleId));
            }

            ModuleId = moduleId;
            WorkStationCode = moduleId;
            _displayName = displayName;
            _configurationChanged = configurationChanged ?? (() => { });
        }

        private readonly string? _displayName;

        public string ModuleId { get; }

        public string DisplayName => !string.IsNullOrWhiteSpace(_displayName)
            ? _displayName
            : ModuleId switch
            {
                MesRelayEndpointResolver.InsulationResistanceModuleId => LanguageManager.Instance["MESR_InsulationResistance"],
                MesRelayEndpointResolver.CapacitanceModuleId => LanguageManager.Instance["MESR_Capacitance"],
                MesRelayEndpointResolver.EcgResistanceModuleId => LanguageManager.Instance["MESR_EcgResistance"],
                _ => ModuleId,
            };

        private bool _enabled;
        public bool Enabled
        {
            get => _enabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _enabled, value);
                _configurationChanged();
            }
        }

        private bool _startworkCheckEnabled;
        public bool StartworkCheckEnabled
        {
            get => _startworkCheckEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _startworkCheckEnabled, value);
                _configurationChanged();
            }
        }

        private bool _finishworkEnabled = true;
        public bool FinishworkEnabled
        {
            get => _finishworkEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _finishworkEnabled, value);
                _configurationChanged();
            }
        }

        private string _lineCode = string.Empty;
        public string LineCode
        {
            get => _lineCode;
            set => this.RaiseAndSetIfChanged(ref _lineCode, value);
        }

        private string _workStationCode = string.Empty;
        public string WorkStationCode
        {
            get => _workStationCode;
            set => this.RaiseAndSetIfChanged(ref _workStationCode, value);
        }

        private int _timeoutSeconds = 30;
        public int TimeoutSeconds
        {
            get => _timeoutSeconds;
            set => this.RaiseAndSetIfChanged(ref _timeoutSeconds, value);
        }

        private string _factory = string.Empty;
        public string Factory
        {
            get => _factory;
            set => this.RaiseAndSetIfChanged(ref _factory, value);
        }

        private string _modelName = string.Empty;
        public string ModelName
        {
            get => _modelName;
            set => this.RaiseAndSetIfChanged(ref _modelName, value);
        }

        private string _assetNo = string.Empty;
        public string AssetNo
        {
            get => _assetNo;
            set => this.RaiseAndSetIfChanged(ref _assetNo, value);
        }

        private string _stage = string.Empty;
        public string Stage
        {
            get => _stage;
            set => this.RaiseAndSetIfChanged(ref _stage, value);
        }

        private string _pnCode = string.Empty;
        public string PnCode
        {
            get => _pnCode;
            set => this.RaiseAndSetIfChanged(ref _pnCode, value);
        }

        private string _inspectionItem = string.Empty;
        public string InspectionItem
        {
            get => _inspectionItem;
            set => this.RaiseAndSetIfChanged(ref _inspectionItem, value);
        }

        public void RefreshLanguageText() =>
            this.RaisePropertyChanged(nameof(DisplayName));
    }

    /// <summary>
    /// 连接设置 ViewModel：通用设置（上传总开关/设备名称/数据库）+ 校验接口 + 上传接口 + Mqtt + 数据获取 + 服务器连接。
    /// 接口配置各自独立存放（MesApi/IoTApi/MqttApi/DataSendApi.json，热更新生效），设备名称虽然集中显示在通用设置页，
    /// 落点仍是所属接口配置（<c>MesApiSettings.DeviceName</c> 等，不单独存文件）；
    /// 页面一次保存同时写入多份配置；上传总开关寄存在软件设置文件里，按字段定点回写避免覆盖其它设置。
    /// </summary>
    public class ConnectionSettingViewModel : ViewModelBase
    {
        private readonly IConfigManager? _configManager;
        private readonly INotificationService _notification;
        private readonly IServerGateway? _serverGateway;
        private readonly IntegrationBindingResolver? _integrationBindings;
        private ConnectionSettings _connectionSettings = new();
        private MesApiSettings _mesApiSettings = new();
        private MesRelayApiSettings _mesRelayApiSettings = new();
        private UploadRetrySettings _uploadRetrySettings = new();
        private IoTApiSettings _iotApiSettings = new();
        private MqttSettings _mqttSettings = new();
        private ServerConnectionSettings _serverSettings = new();
        private DataSendApiSettings _dataSendApiSettings = new();

        #region 通用设置（上传总开关）

        private bool _enableResultUpload;

        /// <summary>测试结果上传功能总开关（false = 全部通道不上传，即使各通道 Enabled=true）</summary>
        public bool EnableResultUpload
        {
            get => _enableResultUpload;
            set => this.RaiseAndSetIfChanged(ref _enableResultUpload, value);
        }

        #endregion

        #region 上传失败缓存重发（框架级）

        private bool _uploadRetryEnabled;

        /// <summary>上传失败缓存重发总开关；关闭时失败只记日志。</summary>
        public bool UploadRetryEnabled
        {
            get => _uploadRetryEnabled;
            set => this.RaiseAndSetIfChanged(ref _uploadRetryEnabled, value);
        }

        private int _uploadRetryIntervalSeconds = 30;

        /// <summary>重发扫描周期（秒）。</summary>
        public int UploadRetryIntervalSeconds
        {
            get => _uploadRetryIntervalSeconds;
            set => this.RaiseAndSetIfChanged(ref _uploadRetryIntervalSeconds, value);
        }

        private int _uploadRetryMaxAttempts = 10;

        /// <summary>单条最大尝试次数，超过后转入死信不再重发。</summary>
        public int UploadRetryMaxAttempts
        {
            get => _uploadRetryMaxAttempts;
            set => this.RaiseAndSetIfChanged(ref _uploadRetryMaxAttempts, value);
        }

        private bool _uploadRetryMesRelayEnabled;

        /// <summary>MES 中转站通道是否纳入缓存重发。</summary>
        public bool UploadRetryMesRelayEnabled
        {
            get => _uploadRetryMesRelayEnabled;
            set => this.RaiseAndSetIfChanged(ref _uploadRetryMesRelayEnabled, value);
        }

        private bool _uploadRetryNotifyOnFinalFailure = true;

        /// <summary>最终失败（转入死信）时是否弹告警卡片。</summary>
        public bool UploadRetryNotifyOnFinalFailure
        {
            get => _uploadRetryNotifyOnFinalFailure;
            set => this.RaiseAndSetIfChanged(ref _uploadRetryNotifyOnFinalFailure, value);
        }

        #endregion

        #region 数据库连接设置

        private DatabaseType _databaseType = DatabaseType.Sqlite;
        public DatabaseType DatabaseType
        {
            get => _databaseType;
            set => this.RaiseAndSetIfChanged(ref _databaseType, value);
        }

        private string _databaseConnectionString = string.Empty;
        public string DatabaseConnectionString
        {
            get => _databaseConnectionString;
            set => this.RaiseAndSetIfChanged(ref _databaseConnectionString, value);
        }

        #endregion

        #region MES WebApi 上传设置

        private string _mesDeviceName = string.Empty;

        /// <summary>MES 设备名称（过站上报 DEVICENO / 结果上传与校验 fixtureid）：三个功能共用；留空回退机器名</summary>
        public string MesDeviceName
        {
            get => _mesDeviceName;
            set => this.RaiseAndSetIfChanged(ref _mesDeviceName, value);
        }

        private bool _mesTestPermitEnabled;

        /// <summary>是否启用测试序列号校验（过漏站校验 TestPermit 接口）</summary>
        public bool MesTestPermitEnabled
        {
            get => _mesTestPermitEnabled;
            set => this.RaiseAndSetIfChanged(ref _mesTestPermitEnabled, value);
        }

        private bool _mesSendValuesEnabled;

        /// <summary>是否启用 MES 接口上传（过站数据上报 SendValues 接口）</summary>
        public bool MesSendValuesEnabled
        {
            get => _mesSendValuesEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesSendValuesEnabled, value);
                this.RaisePropertyChanged(nameof(ShowSendValuesCacheDirectory));
            }
        }

        private bool _mesSendValuesEnableDiskCache;

        /// <summary>MES 接口上传失败时启用磁盘缓存</summary>
        public bool MesSendValuesEnableDiskCache
        {
            get => _mesSendValuesEnableDiskCache;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesSendValuesEnableDiskCache, value);
                this.RaisePropertyChanged(nameof(ShowSendValuesCacheDirectory));
            }
        }

        private string _mesSendValuesCacheDirectory = "MesSendValueCache";

        /// <summary>MES 接口上传磁盘缓存目录</summary>
        public string MesSendValuesCacheDirectory
        {
            get => _mesSendValuesCacheDirectory;
            set => this.RaiseAndSetIfChanged(ref _mesSendValuesCacheDirectory, value);
        }

        private bool _mesSendValuesAsyncUpload;

        /// <summary>MES 接口上传异步执行（独立线程上传，不阻塞状态机运行）</summary>
        public bool MesSendValuesAsyncUpload
        {
            get => _mesSendValuesAsyncUpload;
            set => this.RaiseAndSetIfChanged(ref _mesSendValuesAsyncUpload, value);
        }

        private bool _mesTestUploadEnabled;

        /// <summary>是否启用 TestUpload 接口上传（装备测试结果上传）</summary>
        public bool MesTestUploadEnabled
        {
            get => _mesTestUploadEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesTestUploadEnabled, value);
                this.RaisePropertyChanged(nameof(ShowTestUploadCacheDirectory));
            }
        }

        private bool _mesTestUploadEnableDiskCache;

        /// <summary>TestUpload 接口上传失败时启用磁盘缓存</summary>
        public bool MesTestUploadEnableDiskCache
        {
            get => _mesTestUploadEnableDiskCache;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesTestUploadEnableDiskCache, value);
                this.RaisePropertyChanged(nameof(ShowTestUploadCacheDirectory));
            }
        }

        private string _mesTestUploadCacheDirectory = "MesUploadTestCache";

        /// <summary>TestUpload 接口上传磁盘缓存目录</summary>
        public string MesTestUploadCacheDirectory
        {
            get => _mesTestUploadCacheDirectory;
            set => this.RaiseAndSetIfChanged(ref _mesTestUploadCacheDirectory, value);
        }

        private bool _mesTestUploadAsyncUpload;

        /// <summary>TestUpload 接口上传异步执行（独立线程上传，不阻塞状态机运行）</summary>
        public bool MesTestUploadAsyncUpload
        {
            get => _mesTestUploadAsyncUpload;
            set => this.RaiseAndSetIfChanged(ref _mesTestUploadAsyncUpload, value);
        }

        private string _mesTokenUrl = string.Empty;
        public string MesTokenUrl
        {
            get => _mesTokenUrl;
            set => this.RaiseAndSetIfChanged(ref _mesTokenUrl, value);
        }

        private string _mesClientId = string.Empty;
        public string MesClientId
        {
            get => _mesClientId;
            set => this.RaiseAndSetIfChanged(ref _mesClientId, value);
        }

        private string _mesClientSecret = string.Empty;
        public string MesClientSecret
        {
            get => _mesClientSecret;
            set => this.RaiseAndSetIfChanged(ref _mesClientSecret, value);
        }

        private string _mesSendValuesUrl = string.Empty;
        public string MesSendValuesUrl
        {
            get => _mesSendValuesUrl;
            set => this.RaiseAndSetIfChanged(ref _mesSendValuesUrl, value);
        }

        private string _mesTestPermitUrl = string.Empty;
        public string MesTestPermitUrl
        {
            get => _mesTestPermitUrl;
            set => this.RaiseAndSetIfChanged(ref _mesTestPermitUrl, value);
        }

        private string _mesTestUploadUrl = string.Empty;
        public string MesTestUploadUrl
        {
            get => _mesTestUploadUrl;
            set => this.RaiseAndSetIfChanged(ref _mesTestUploadUrl, value);
        }

        private string _mesAppId = string.Empty;
        public string MesAppId
        {
            get => _mesAppId;
            set => this.RaiseAndSetIfChanged(ref _mesAppId, value);
        }

        private int _mesTimeoutSeconds = 30;
        public int MesTimeoutSeconds
        {
            get => _mesTimeoutSeconds;
            set => this.RaiseAndSetIfChanged(ref _mesTimeoutSeconds, value);
        }

        private bool _mesRelayEnabled;
        public bool MesRelayEnabled
        {
            get => _mesRelayEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesRelayEnabled, value);
                RefreshMesRelayConfigurationError();
            }
        }

        private string _mesRelayUrl = string.Empty;
        public string MesRelayUrl
        {
            get => _mesRelayUrl;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesRelayUrl, value);
                RefreshMesRelayConfigurationError();
            }
        }

        private bool _mesRelayStartworkCheckEnabled;
        public bool MesRelayStartworkCheckEnabled
        {
            get => _mesRelayStartworkCheckEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesRelayStartworkCheckEnabled, value);
                RefreshMesRelayConfigurationError();
            }
        }

        private bool _mesRelayFinishworkEnabled = true;
        public bool MesRelayFinishworkEnabled
        {
            get => _mesRelayFinishworkEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _mesRelayFinishworkEnabled, value);
                RefreshMesRelayConfigurationError();
            }
        }

        private string _mesRelayLineCode = string.Empty;
        public string MesRelayLineCode
        {
            get => _mesRelayLineCode;
            set => this.RaiseAndSetIfChanged(ref _mesRelayLineCode, value);
        }

        private string _mesRelayWorkStationCode = MesRelayEndpointResolver.InternalResistanceModuleId;
        public string MesRelayWorkStationCode
        {
            get => _mesRelayWorkStationCode;
            set => this.RaiseAndSetIfChanged(ref _mesRelayWorkStationCode, value);
        }

        private string _mesRelayConfigurationError = string.Empty;
        public string MesRelayConfigurationError
        {
            get => _mesRelayConfigurationError;
            private set => this.RaiseAndSetIfChanged(ref _mesRelayConfigurationError, value);
        }

        public bool HasMesRelayConfigurationError => !string.IsNullOrEmpty(MesRelayConfigurationError);

        private void RefreshMesRelayConfigurationError()
        {
            bool uploadRequested =
                (MesRelayEnabled && (MesRelayStartworkCheckEnabled || MesRelayFinishworkEnabled))
                || MesRelayTypeEndpoints.Any(endpoint =>
                    endpoint.Enabled && (endpoint.StartworkCheckEnabled || endpoint.FinishworkEnabled));
            MesRelayConfigurationError = uploadRequested && string.IsNullOrWhiteSpace(MesRelayUrl)
                ? LanguageManager.Instance["MESR_TypeEndpoint_UrlRequired"]
                : string.Empty;
            this.RaisePropertyChanged(nameof(HasMesRelayConfigurationError));
        }

        private int _mesRelayTimeoutSeconds = 30;
        public int MesRelayTimeoutSeconds
        {
            get => _mesRelayTimeoutSeconds;
            set => this.RaiseAndSetIfChanged(ref _mesRelayTimeoutSeconds, value);
        }

        private string _mesRelayFactory = string.Empty;
        public string MesRelayFactory
        {
            get => _mesRelayFactory;
            set => this.RaiseAndSetIfChanged(ref _mesRelayFactory, value);
        }

        private string _mesRelayAssetNo = string.Empty;
        public string MesRelayAssetNo
        {
            get => _mesRelayAssetNo;
            set => this.RaiseAndSetIfChanged(ref _mesRelayAssetNo, value);
        }

        private string _mesRelayStage = string.Empty;
        public string MesRelayStage
        {
            get => _mesRelayStage;
            set => this.RaiseAndSetIfChanged(ref _mesRelayStage, value);
        }

        private string _mesRelayPnCode = string.Empty;
        public string MesRelayPnCode
        {
            get => _mesRelayPnCode;
            set => this.RaiseAndSetIfChanged(ref _mesRelayPnCode, value);
        }

        private string _mesRelayModelName = string.Empty;
        public string MesRelayModelName
        {
            get => _mesRelayModelName;
            set => this.RaiseAndSetIfChanged(ref _mesRelayModelName, value);
        }

        private string _mesRelayInspectionItem = string.Empty;
        public string MesRelayInspectionItem
        {
            get => _mesRelayInspectionItem;
            set => this.RaiseAndSetIfChanged(ref _mesRelayInspectionItem, value);
        }

        /// <summary>三个独立类型端点编辑器；内阻由上方顶层兼容卡片管理。</summary>
        public ObservableCollection<MesRelayTypeEndpointViewModel> MesRelayTypeEndpoints { get; } = [];

        /// <summary>显示 SendValues 磁盘缓存目录（上传启用且勾选磁盘缓存）</summary>
        public bool ShowSendValuesCacheDirectory => MesSendValuesEnabled && MesSendValuesEnableDiskCache;

        /// <summary>显示 TestUpload 磁盘缓存目录（上传启用且勾选磁盘缓存）</summary>
        public bool ShowTestUploadCacheDirectory => MesTestUploadEnabled && MesTestUploadEnableDiskCache;

        #endregion

        #region IoT WebApi 上传设置

        private string _iotDeviceName = string.Empty;

        /// <summary>IoT 设备名称（报文 Resource）：监控与结果上报共用；留空回退机器名</summary>
        public string IoTDeviceName
        {
            get => _iotDeviceName;
            set => this.RaiseAndSetIfChanged(ref _iotDeviceName, value);
        }

        private bool _iotMonitorEnabled;

        /// <summary>是否启用监控数据上传（达到计时时间上报一次设备状态）</summary>
        public bool IoTMonitorEnabled
        {
            get => _iotMonitorEnabled;
            set => this.RaiseAndSetIfChanged(ref _iotMonitorEnabled, value);
        }

        private int _iotMonitorIntervalSeconds = 60;

        /// <summary>监控数据上报间隔（秒）</summary>
        public int IoTMonitorIntervalSeconds
        {
            get => _iotMonitorIntervalSeconds;
            set => this.RaiseAndSetIfChanged(ref _iotMonitorIntervalSeconds, value);
        }

        private bool _iotDataCollectEnabled;

        /// <summary>是否启用测试结果上传（测试结束后上传，同 MES 上传语义）</summary>
        public bool IoTDataCollectEnabled
        {
            get => _iotDataCollectEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _iotDataCollectEnabled, value);
                this.RaisePropertyChanged(nameof(ShowDataCollectCacheDirectory));
            }
        }

        private bool _iotDataCollectEnableDiskCache;

        /// <summary>测试结果上传失败时启用磁盘缓存</summary>
        public bool IoTDataCollectEnableDiskCache
        {
            get => _iotDataCollectEnableDiskCache;
            set
            {
                this.RaiseAndSetIfChanged(ref _iotDataCollectEnableDiskCache, value);
                this.RaisePropertyChanged(nameof(ShowDataCollectCacheDirectory));
            }
        }

        private string _iotDataCollectCacheDirectory = "IoTDataCollectCache";

        /// <summary>测试结果上传磁盘缓存目录</summary>
        public string IoTDataCollectCacheDirectory
        {
            get => _iotDataCollectCacheDirectory;
            set => this.RaiseAndSetIfChanged(ref _iotDataCollectCacheDirectory, value);
        }

        private bool _iotDataCollectAsyncUpload;

        /// <summary>测试结果上传异步执行（独立线程上传，不阻塞状态机运行）</summary>
        public bool IoTDataCollectAsyncUpload
        {
            get => _iotDataCollectAsyncUpload;
            set => this.RaiseAndSetIfChanged(ref _iotDataCollectAsyncUpload, value);
        }

        private string _iotMonitorUrl = string.Empty;
        public string IoTMonitorUrl
        {
            get => _iotMonitorUrl;
            set => this.RaiseAndSetIfChanged(ref _iotMonitorUrl, value);
        }

        private string _iotDataCollectUrl = string.Empty;
        public string IoTDataCollectUrl
        {
            get => _iotDataCollectUrl;
            set => this.RaiseAndSetIfChanged(ref _iotDataCollectUrl, value);
        }

        private int _iotTimeoutSeconds = 30;
        public int IoTTimeoutSeconds
        {
            get => _iotTimeoutSeconds;
            set => this.RaiseAndSetIfChanged(ref _iotTimeoutSeconds, value);
        }

        /// <summary>显示测试结果上传磁盘缓存目录（上传启用且勾选磁盘缓存）</summary>
        public bool ShowDataCollectCacheDirectory => IoTDataCollectEnabled && IoTDataCollectEnableDiskCache;

        #endregion

        #region 内部线体平台上传设置

        private string _dataSendDeviceName = string.Empty;

        /// <summary>内部线体平台设备名称（报文 DeviceName）；留空回退机器名</summary>
        public string DataSendDeviceName
        {
            get => _dataSendDeviceName;
            set => this.RaiseAndSetIfChanged(ref _dataSendDeviceName, value);
        }

        private bool _dataSendEnabled;

        /// <summary>是否启用数采平台上传</summary>
        public bool DataSendEnabled
        {
            get => _dataSendEnabled;
            set => this.RaiseAndSetIfChanged(ref _dataSendEnabled, value);
        }

        private bool _dataSendEnableDiskCache;

        /// <summary>数采上传失败时启用磁盘缓存</summary>
        public bool DataSendEnableDiskCache
        {
            get => _dataSendEnableDiskCache;
            set => this.RaiseAndSetIfChanged(ref _dataSendEnableDiskCache, value);
        }

        private string _dataSendUrl = string.Empty;
        public string DataSendUrl
        {
            get => _dataSendUrl;
            set => this.RaiseAndSetIfChanged(ref _dataSendUrl, value);
        }

        private string _dataSendTokenUrl = string.Empty;
        public string DataSendTokenUrl
        {
            get => _dataSendTokenUrl;
            set => this.RaiseAndSetIfChanged(ref _dataSendTokenUrl, value);
        }

        private int _dataSendTimeoutSeconds = 30;
        public int DataSendTimeoutSeconds
        {
            get => _dataSendTimeoutSeconds;
            set => this.RaiseAndSetIfChanged(ref _dataSendTimeoutSeconds, value);
        }

        #endregion

        #region Mqtt 上传设置

        private string _mqttBrokerIp = string.Empty;
        public string MqttBrokerIp
        {
            get => _mqttBrokerIp;
            set => this.RaiseAndSetIfChanged(ref _mqttBrokerIp, value);
        }

        private int _mqttPort = 1883;
        public int MqttPort
        {
            get => _mqttPort;
            set => this.RaiseAndSetIfChanged(ref _mqttPort, value);
        }

        private int _mqttConnectTimeoutSeconds = 10;
        public int MqttConnectTimeoutSeconds
        {
            get => _mqttConnectTimeoutSeconds;
            set => this.RaiseAndSetIfChanged(ref _mqttConnectTimeoutSeconds, value);
        }

        private int _mqttReconnectIntervalSeconds = 5;
        public int MqttReconnectIntervalSeconds
        {
            get => _mqttReconnectIntervalSeconds;
            set => this.RaiseAndSetIfChanged(ref _mqttReconnectIntervalSeconds, value);
        }

        private int _mqttKeepAliveSeconds = 60;
        public int MqttKeepAliveSeconds
        {
            get => _mqttKeepAliveSeconds;
            set => this.RaiseAndSetIfChanged(ref _mqttKeepAliveSeconds, value);
        }

        private string _mqttUsername = string.Empty;
        public string MqttUsername
        {
            get => _mqttUsername;
            set => this.RaiseAndSetIfChanged(ref _mqttUsername, value);
        }

        private string _mqttPassword = string.Empty;
        public string MqttPassword
        {
            get => _mqttPassword;
            set => this.RaiseAndSetIfChanged(ref _mqttPassword, value);
        }

        private bool _mqttEnableDiskCache = true;
        public bool MqttEnableDiskCache
        {
            get => _mqttEnableDiskCache;
            set => this.RaiseAndSetIfChanged(ref _mqttEnableDiskCache, value);
        }

        private string _mqttCacheDirectory = "MqttCache";
        public string MqttCacheDirectory
        {
            get => _mqttCacheDirectory;
            set => this.RaiseAndSetIfChanged(ref _mqttCacheDirectory, value);
        }

        private bool _mqttStandardEnabled;
        public bool MqttStandardEnabled
        {
            get => _mqttStandardEnabled;
            set => this.RaiseAndSetIfChanged(ref _mqttStandardEnabled, value);
        }

        private string _mqttStandardDeviceId = string.Empty;
        public string MqttStandardDeviceId
        {
            get => _mqttStandardDeviceId;
            set => this.RaiseAndSetIfChanged(ref _mqttStandardDeviceId, value);
        }

        private string _mqttStandardDeviceType = string.Empty;
        public string MqttStandardDeviceType
        {
            get => _mqttStandardDeviceType;
            set => this.RaiseAndSetIfChanged(ref _mqttStandardDeviceType, value);
        }

        private string _mqttStandardStationCode = string.Empty;
        public string MqttStandardStationCode
        {
            get => _mqttStandardStationCode;
            set => this.RaiseAndSetIfChanged(ref _mqttStandardStationCode, value);
        }

        private string _mqttStandardTopic = string.Empty;
        public string MqttStandardTopic
        {
            get => _mqttStandardTopic;
            set => this.RaiseAndSetIfChanged(ref _mqttStandardTopic, value);
        }

        private int _mqttStandardQosLevel = 1;
        public int MqttStandardQosLevel
        {
            get => _mqttStandardQosLevel;
            set => this.RaiseAndSetIfChanged(ref _mqttStandardQosLevel, value);
        }

        private bool _mqttStandardRetained;
        public bool MqttStandardRetained
        {
            get => _mqttStandardRetained;
            set => this.RaiseAndSetIfChanged(ref _mqttStandardRetained, value);
        }

        private bool _mqttDongliEnabled;
        public bool MqttDongliEnabled
        {
            get => _mqttDongliEnabled;
            set => this.RaiseAndSetIfChanged(ref _mqttDongliEnabled, value);
        }

        private string _mqttDongliDeviceId = string.Empty;
        public string MqttDongliDeviceId
        {
            get => _mqttDongliDeviceId;
            set => this.RaiseAndSetIfChanged(ref _mqttDongliDeviceId, value);
        }

        private string _mqttDongliDeviceType = string.Empty;
        public string MqttDongliDeviceType
        {
            get => _mqttDongliDeviceType;
            set => this.RaiseAndSetIfChanged(ref _mqttDongliDeviceType, value);
        }

        private string _mqttDongliStationCode = string.Empty;
        public string MqttDongliStationCode
        {
            get => _mqttDongliStationCode;
            set => this.RaiseAndSetIfChanged(ref _mqttDongliStationCode, value);
        }

        private string _mqttDongliTopic = string.Empty;
        public string MqttDongliTopic
        {
            get => _mqttDongliTopic;
            set => this.RaiseAndSetIfChanged(ref _mqttDongliTopic, value);
        }

        private int _mqttDongliQosLevel = 1;
        public int MqttDongliQosLevel
        {
            get => _mqttDongliQosLevel;
            set => this.RaiseAndSetIfChanged(ref _mqttDongliQosLevel, value);
        }

        private bool _mqttDongliRetained;
        public bool MqttDongliRetained
        {
            get => _mqttDongliRetained;
            set => this.RaiseAndSetIfChanged(ref _mqttDongliRetained, value);
        }

        #endregion

        #region 服务器连接设置（ST-11）

        private bool _serverEnabled;

        /// <summary>是否启用服务器连接（HTTP + SignalR）。关闭后指示灯置灰、离线门禁生效。</summary>
        public bool ServerEnabled
        {
            get => _serverEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _serverEnabled, value);
                UpdateServerCredentialsMissing();
            }
        }

        private string _serverBaseUrl = string.Empty;
        public string ServerBaseUrl
        {
            get => _serverBaseUrl;
            set => this.RaiseAndSetIfChanged(ref _serverBaseUrl, value);
        }

        private string _serverHubUrl = string.Empty;
        public string ServerHubUrl
        {
            get => _serverHubUrl;
            set => this.RaiseAndSetIfChanged(ref _serverHubUrl, value);
        }

        private int _serverHeartbeatSeconds = 10;
        public int ServerHeartbeatSeconds
        {
            get => _serverHeartbeatSeconds;
            set => this.RaiseAndSetIfChanged(ref _serverHeartbeatSeconds, value);
        }

        private int _serverReconnectSeconds = 5;
        public int ServerReconnectSeconds
        {
            get => _serverReconnectSeconds;
            set => this.RaiseAndSetIfChanged(ref _serverReconnectSeconds, value);
        }

        private string _serverDeviceDisplayName = string.Empty;

        /// <summary>
        /// 自定义设备名称（可空）：上报后服务端把它置于自动生成的设备名（机器名）最前，
        /// 用于在服务端设备列表与备份历史里认出是哪台设备。
        /// </summary>
        public string ServerDeviceDisplayName
        {
            get => _serverDeviceDisplayName;
            set => this.RaiseAndSetIfChanged(ref _serverDeviceDisplayName, value);
        }

        private string _serverProductKey = string.Empty;

        /// <summary>平台授权产品键（站点级覆盖）；留空 = 使用安装包内嵌产品身份。</summary>
        public string ServerProductKey
        {
            get => _serverProductKey;
            set => this.RaiseAndSetIfChanged(ref _serverProductKey, value);
        }

        /// <summary>
        /// 客户端运行时标识（只读）：取当前进程实际 RID（如 win-x64/win-arm64），
        /// 检查更新、清单匹配与设备注册均以此为准，不再由用户编辑。
        /// </summary>
        public string ServerRuntimeIdentifier => ServerClientOptions.CurrentRuntimeIdentifier;

        private string _serverAppKey = string.Empty;

        /// <summary>应用键（平台 M2M <c>X-App-Key</c>）：管理台为设备接入应用创建的标识。</summary>
        public string ServerAppKey
        {
            get => _serverAppKey;
            set
            {
                this.RaiseAndSetIfChanged(ref _serverAppKey, value);
                UpdateServerCredentialsMissing();
            }
        }

        private string _serverApiKey = string.Empty;

        /// <summary>应用 API Key（平台 M2M <c>X-Api-Key</c>）：管理台按应用签发，仅存本机配置。</summary>
        public string ServerApiKey
        {
            get => _serverApiKey;
            set
            {
                this.RaiseAndSetIfChanged(ref _serverApiKey, value);
                UpdateServerCredentialsMissing();
            }
        }

        private bool _serverCredentialsMissing;

        /// <summary>已启用连接但 AppKey/ApiKey 任一为空时为 true，页面据此显示红色警示（网关会保持 Disabled，不会拿空凭据去试）。
        /// 新平台默认不内置任何凭据，凭据由管理台按应用签发后现场录入；空凭据在启用后就会触发本警示。</summary>
        public bool ServerCredentialsMissing
        {
            get => _serverCredentialsMissing;
            private set => this.RaiseAndSetIfChanged(ref _serverCredentialsMissing, value);
        }

        private void UpdateServerCredentialsMissing() =>
            ServerCredentialsMissing = ServerEnabled
                && (string.IsNullOrWhiteSpace(ServerAppKey) || string.IsNullOrWhiteSpace(ServerApiKey));

        private string _serverPermissionManifestText = string.Empty;

        /// <summary>
        /// 权限清单只读状态（M2.1）：已锁定/待上报/未锁定/上报失败(码)。
        /// 锁定/解锁只在平台管理台执行，这里不提供按钮，也不展示 API Key。
        /// </summary>
        public string ServerPermissionManifestText
        {
            get => _serverPermissionManifestText;
            private set => this.RaiseAndSetIfChanged(ref _serverPermissionManifestText, value);
        }

        private void UpdateServerPermissionManifestText()
        {
            PermissionManifestStatus status = _serverGateway?.PermissionManifestStatus ?? PermissionManifestStatus.Unknown;
            int? errorCode = _serverGateway?.PermissionManifestErrorCode;
            ServerPermissionManifestText = status switch
            {
                PermissionManifestStatus.Locked => LanguageManager.Instance["CSV_ServerPermissionManifestLocked"],
                PermissionManifestStatus.Pending => LanguageManager.Instance["CSV_ServerPermissionManifestPending"],
                PermissionManifestStatus.Unlocked => LanguageManager.Instance["CSV_ServerPermissionManifestUnlocked"],
                PermissionManifestStatus.UploadFailed => string.Format(
                    LanguageManager.Instance["CSV_ServerPermissionManifestFailedFormat"],
                    errorCode?.ToString() ?? "-"),
                _ => LanguageManager.Instance["CSV_ServerPermissionManifestUnknown"],
            };
        }

        #endregion

        // 可用的数据库类型列表
        public static Array AvailableDatabaseTypes => Enum.GetValues(typeof(DatabaseType));

        // 可用的 QoS 等级（0 最多一次 / 1 至少一次 / 2 恰好一次）
        public static int[] AvailableQosLevels => [0, 1, 2];

        // 命令
        public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ResetCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ResetToDefaultCommand { get; }

        // 保存/重置按钮权限（响应式，随登录状态自动更新）
        private readonly ObservableAsPropertyHelper<bool> _canSave;
        public bool CanSave => _canSave.Value;

        private readonly ObservableAsPropertyHelper<bool> _canReset;
        public bool CanReset => _canReset.Value;

        // 服务器连接凭据明文查看权限（ViewServerPassword）：控制 API Key PasswordBox 眼睛按钮显隐，无权限只见掩码（值仍可编辑保存）
        private readonly ObservableAsPropertyHelper<bool> _canRevealServerApiKey;
        public bool CanRevealServerApiKey => _canRevealServerApiKey.Value;

        // 按钮状态（替代IsSaving和IsSuccess）
        private SaveButtonState _buttonState = SaveButtonState.Default;
        public SaveButtonState ButtonState
        {
            get => _buttonState;
            set => this.RaiseAndSetIfChanged(ref _buttonState, value);
        }

        public ConnectionSettingViewModel(
            IConfigManager configManager,
            IPermissionService permissionService,
            INotificationService notification,
            IServerGateway serverGateway,
            IntegrationBindingResolver? integrationBindings = null)
        {
            _configManager = configManager;
            _notification = notification;
            _serverGateway = serverGateway;
            _integrationBindings = integrationBindings;
            LoadSettings();

            // 创建命令
            SaveCommand = ReactiveCommand.CreateFromTask(SaveSettingsAsync);
            ResetCommand = ReactiveCommand.Create(LoadSettings);
            ResetToDefaultCommand = ReactiveCommand.CreateFromTask(ResetToDefaultSettingsAsync);

            // 按钮权限（响应式，随登录状态自动更新）
            _canSave = permissionService.ObservePermission(PermissionType.SaveButton)
                .ToProperty(this, x => x.CanSave);
            _canReset = permissionService.ObservePermission(PermissionType.ResetButton)
                .ToProperty(this, x => x.CanReset);
            _canRevealServerApiKey = permissionService.ObservePermission(PermissionType.ViewServerPassword)
                .ToProperty(this, x => x.CanRevealServerApiKey);

            // 清单状态在换令牌后异步变化：随连接状态与语言切换刷新只读文案。
            _serverGateway?.ObserveState().Subscribe(_ => UpdateServerPermissionManifestText());
            LanguageChanged.Subscribe(_ =>
            {
                UpdateServerPermissionManifestText();
                RefreshMesRelayConfigurationError();
                foreach (MesRelayTypeEndpointViewModel endpoint in MesRelayTypeEndpoints)
                {
                    endpoint.RefreshLanguageText();
                }
            });
            UpdateServerPermissionManifestText();
        }

        /// <summary>
        /// 从四份配置文件加载到界面属性
        /// </summary>
        public void LoadSettings()
        {
            try
            {
                _connectionSettings = _configManager?.Get<ConnectionSettings>() ?? new ConnectionSettings();
                _mesApiSettings = _configManager?.Get<MesApiSettings>() ?? new MesApiSettings();
                _mesRelayApiSettings = _configManager?.Get<MesRelayApiSettings>() ?? new MesRelayApiSettings();
                _uploadRetrySettings = _configManager?.Get<UploadRetrySettings>() ?? new UploadRetrySettings();
                _iotApiSettings = _configManager?.Get<IoTApiSettings>() ?? new IoTApiSettings();
                _mqttSettings = _configManager?.Get<MqttSettings>() ?? new MqttSettings();
                _serverSettings = _configManager?.Get<ServerConnectionSettings>() ?? new ServerConnectionSettings();
                _dataSendApiSettings = _configManager?.Get<DataSendApiSettings>() ?? new DataSendApiSettings();

                // 通用设置：总开关寄存在软件设置文件里（Peek 免拷贝只读）。
                // 设备名称与之无关：仍随各接口配置加载（MQTT 两通道取 DeviceId），只是编辑入口集中在通用设置页。
                EnableResultUpload = _configManager?.Peek<SoftwareSettings, bool>(s => s.EnableResultUpload) ?? false;

                // 数据库设置
                DatabaseType = _connectionSettings.DatabaseType;
                DatabaseConnectionString = _connectionSettings.DatabaseConnectionString;

                // MES WebApi 设置（三功能独立使能，Token/超时为公共配置）
                MesDeviceName = _mesApiSettings.DeviceName;
                MesTestPermitEnabled = _mesApiSettings.TestPermitEnabled;
                MesSendValuesEnabled = _mesApiSettings.SendValuesEnabled;
                MesSendValuesEnableDiskCache = _mesApiSettings.SendValuesEnableDiskCache;
                MesSendValuesCacheDirectory = _mesApiSettings.SendValuesCacheDirectory;
                MesSendValuesAsyncUpload = _mesApiSettings.SendValuesAsyncUpload;
                MesTestUploadEnabled = _mesApiSettings.TestUploadEnabled;
                MesTestUploadEnableDiskCache = _mesApiSettings.TestUploadEnableDiskCache;
                MesTestUploadCacheDirectory = _mesApiSettings.TestUploadCacheDirectory;
                MesTestUploadAsyncUpload = _mesApiSettings.TestUploadAsyncUpload;
                MesTokenUrl = _mesApiSettings.TokenUrl;
                MesClientId = _mesApiSettings.ClientId;
                MesClientSecret = _mesApiSettings.ClientSecret;
                MesSendValuesUrl = _mesApiSettings.SendValuesUrl;
                MesTestPermitUrl = _mesApiSettings.TestPermitUrl;
                MesTestUploadUrl = _mesApiSettings.TestUploadUrl;
                MesAppId = _mesApiSettings.AppId;
                MesTimeoutSeconds = _mesApiSettings.TimeoutSeconds;

                // MES 中转站接口上传设置
                MesRelayEnabled = _mesRelayApiSettings.Enabled;
                MesRelayUrl = _mesRelayApiSettings.UploadUrl;
                MesRelayStartworkCheckEnabled = _mesRelayApiSettings.StartworkCheckEnabled;
                MesRelayFinishworkEnabled = _mesRelayApiSettings.FinishworkEnabled;
                MesRelayLineCode = _mesRelayApiSettings.LineCode ?? string.Empty;
                MesRelayWorkStationCode = string.IsNullOrWhiteSpace(_mesRelayApiSettings.WorkStationCode)
                    ? MesRelayEndpointResolver.InternalResistanceModuleId
                    : _mesRelayApiSettings.WorkStationCode;
                MesRelayTimeoutSeconds = _mesRelayApiSettings.TimeoutSeconds;
                MesRelayFactory = _mesRelayApiSettings.Factory;
                MesRelayAssetNo = _mesRelayApiSettings.AssetNo;
                MesRelayStage = _mesRelayApiSettings.Stage;
                MesRelayPnCode = _mesRelayApiSettings.PnCode;
                MesRelayModelName = _mesRelayApiSettings.ModelName;
                MesRelayInspectionItem = _mesRelayApiSettings.InspectionItem;
                LoadMesRelayTypeEndpoints(_mesRelayApiSettings.TypeEndpoints);

                // 上传失败缓存重发（框架级能力；默认不接管任何通道）
                UploadRetryEnabled = _uploadRetrySettings.Enabled;
                UploadRetryIntervalSeconds = _uploadRetrySettings.RetryIntervalSeconds;
                UploadRetryMaxAttempts = _uploadRetrySettings.MaxAttempts;
                UploadRetryMesRelayEnabled = _uploadRetrySettings.ChannelIds.Contains("MESRelay", StringComparer.OrdinalIgnoreCase);
                UploadRetryNotifyOnFinalFailure = _uploadRetrySettings.NotifyOnFinalFailure;

                // IoT WebApi 设置（监控/结果两功能独立使能）
                IoTDeviceName = _iotApiSettings.DeviceName;
                IoTMonitorEnabled = _iotApiSettings.MonitorEnabled;
                IoTMonitorIntervalSeconds = _iotApiSettings.MonitorIntervalSeconds;
                IoTDataCollectEnabled = _iotApiSettings.DataCollectEnabled;
                IoTDataCollectEnableDiskCache = _iotApiSettings.DataCollectEnableDiskCache;
                IoTDataCollectCacheDirectory = _iotApiSettings.DataCollectCacheDirectory;
                IoTDataCollectAsyncUpload = _iotApiSettings.DataCollectAsyncUpload;
                IoTMonitorUrl = _iotApiSettings.MonitorUrl;
                IoTDataCollectUrl = _iotApiSettings.DataCollectUrl;
                IoTTimeoutSeconds = _iotApiSettings.TimeoutSeconds;

                // 数采平台设置
                DataSendDeviceName = _dataSendApiSettings.DeviceName;
                DataSendEnabled = _dataSendApiSettings.DataSendEnabled;
                DataSendEnableDiskCache = _dataSendApiSettings.DataSendEnableDiskCache;
                DataSendUrl = _dataSendApiSettings.DataUrl;
                DataSendTokenUrl = _dataSendApiSettings.TokenUrl;
                DataSendTimeoutSeconds = _dataSendApiSettings.TimeoutSeconds;

                // Mqtt 设置
                MqttBrokerIp = _mqttSettings.BrokerIp;
                MqttPort = _mqttSettings.Port;
                MqttConnectTimeoutSeconds = _mqttSettings.ConnectTimeoutSeconds;
                MqttReconnectIntervalSeconds = _mqttSettings.ReconnectIntervalSeconds;
                MqttKeepAliveSeconds = _mqttSettings.KeepAliveSeconds;
                MqttUsername = _mqttSettings.Username;
                MqttPassword = _mqttSettings.Password;
                MqttEnableDiskCache = _mqttSettings.EnableDiskCache;
                MqttCacheDirectory = _mqttSettings.CacheDirectory;
                MqttStandardEnabled = _mqttSettings.StandardEnabled;
                MqttStandardDeviceId = _mqttSettings.StandardDeviceId;
                MqttStandardDeviceType = _mqttSettings.StandardDeviceType;
                MqttStandardStationCode = _mqttSettings.StandardStationCode;
                MqttStandardTopic = _mqttSettings.StandardTopic;
                MqttStandardQosLevel = _mqttSettings.StandardQosLevel;
                MqttStandardRetained = _mqttSettings.StandardRetained;
                MqttDongliEnabled = _mqttSettings.DongliEnabled;
                MqttDongliDeviceId = _mqttSettings.DongliDeviceId;
                MqttDongliDeviceType = _mqttSettings.DongliDeviceType;
                MqttDongliStationCode = _mqttSettings.DongliStationCode;
                MqttDongliTopic = _mqttSettings.DongliTopic;
                MqttDongliQosLevel = _mqttSettings.DongliQosLevel;
                MqttDongliRetained = _mqttSettings.DongliRetained;

                // 服务器连接设置（ST-11）
                ServerEnabled = _serverSettings.Enabled;
                // 旧机器上可能存有空白端点的已落盘 JSON：加载时用属性默认值（新平台设备通路）回填；
                // 已有非空白值不改，用户手工填过的地址/账号不会被顶掉。凭据默认值为空，必须现场配置。
                var serverDefaults = new ServerConnectionSettings();
                ServerBaseUrl = string.IsNullOrWhiteSpace(_serverSettings.BaseUrl)
                    ? serverDefaults.BaseUrl : _serverSettings.BaseUrl;
                string hubUrl = ServerConnectionSettings.NormalizeHubUrl(_serverSettings.HubUrl);
                ServerHubUrl = string.IsNullOrWhiteSpace(hubUrl) ? serverDefaults.HubUrl : hubUrl;
                ServerHeartbeatSeconds = _serverSettings.HeartbeatSeconds;
                ServerReconnectSeconds = _serverSettings.ReconnectSeconds;
                ServerDeviceDisplayName = _serverSettings.DeviceDisplayName;
                // 产品键为空时回填编译期内置产品身份（full/full-lic 等）；仍允许现场按站点覆盖。
                ServerProductKey = string.IsNullOrWhiteSpace(_serverSettings.ProductKey)
                    ? AppBranchIdentity.Current : _serverSettings.ProductKey;
                ServerAppKey = _serverSettings.AppKey ?? string.Empty;
                ServerApiKey = _serverSettings.ApiKey ?? string.Empty;
                UpdateServerCredentialsMissing();
            }
            catch (Exception ex)
            {
                AppLogger.Error(LanguageManager.Instance["CSV_LoadFailed"] + ": " + ex.Message, ex, category: LogCategory.Config);
            }
        }

        /// <summary>
        /// 恢复默认设置（重置页面管理的四份配置）。
        /// 阶段 4 D4b：由 <c>async void</c> 收为 <see cref="Task"/> 并交给 <c>CreateFromTask</c>——
        /// 旧的 <c>ReactiveCommand.Create(异步方法)</c> 会把方法当普通 <c>Action</c> 即发即回，
        /// 命令立刻变为空闲（能重复点）、异常逃出 ReactiveCommand 的 Caught 通道（无人观察，直接导致进程崩溃）。
        /// </summary>
        private async Task ResetToDefaultSettingsAsync()
        {
            try
            {
                // 显示二次确认弹窗
                var result = AppFramework.UI.Controls.AntMessageBox.Show(
                    LanguageManager.Instance["CSV_ConfirmResetDefault"],
                    LanguageManager.Instance["CSV_ConfirmResetDefaultTitle"],
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes || result == MessageBoxResult.OK)
                {
                    _connectionSettings = _configManager?.Reset<ConnectionSettings>() ?? new ConnectionSettings();
                    _mesApiSettings = _configManager?.Reset<MesApiSettings>() ?? new MesApiSettings();
                    _mesRelayApiSettings = _configManager?.Reset<MesRelayApiSettings>() ?? new MesRelayApiSettings();
                    _iotApiSettings = _configManager?.Reset<IoTApiSettings>() ?? new IoTApiSettings();
                    _mqttSettings = _configManager?.Reset<MqttSettings>() ?? new MqttSettings();
                    _serverSettings = _configManager?.Reset<ServerConnectionSettings>() ?? new ServerConnectionSettings();
                    _dataSendApiSettings = _configManager?.Reset<DataSendApiSettings>() ?? new DataSendApiSettings();

                    // 总开关寄存在软件设置文件里：只定点恢复这一项，不碰软件设置页的其它字段
                    if (_configManager != null)
                    {
                        await _configManager.UpdateAsync<SoftwareSettings>(s => s.EnableResultUpload = new SoftwareSettings().EnableResultUpload);
                    }

                    LoadSettings();

                    if (_configManager != null)
                    {
                        await _configManager.SetAsync(_connectionSettings);
                        await _configManager.SetAsync(_mesApiSettings);
                        await _configManager.SetAsync(_mesRelayApiSettings);
                        await _configManager.SetAsync(_iotApiSettings);
                        await _configManager.SetAsync(_mqttSettings);
                        await _configManager.SetAsync(_serverSettings);
                        await _configManager.SetAsync(_dataSendApiSettings);
                    }

                    // 记录日志
                    AppLogger.Info(LanguageManager.Instance["CSV_ResetDefaultSuccessLog"], category: LogCategory.Config);

                    // 显示成功提示
                    _notification.Success(LanguageManager.Instance["CSV_ResetDefaultSuccess"]);
                }
            }
            catch (Exception ex)
            {
                // 记录错误日志
                AppLogger.Error(LanguageManager.Instance["CSV_ResetDefaultFailed"] + ": " + ex.Message, ex, category: LogCategory.Config);
                // 显示错误提示
                _notification.Error(LanguageManager.Instance["CSV_ResetDefaultFailed"]);
            }
        }

        private async Task SaveSettingsAsync()
        {
            // 设置保存状态
            ButtonState = SaveButtonState.Saving;
            RefreshMesRelayConfigurationError();

            string? duplicateWorkStationCode = new[]
                {
                    string.IsNullOrWhiteSpace(MesRelayWorkStationCode)
                        ? MesRelayEndpointResolver.InternalResistanceModuleId
                        : MesRelayWorkStationCode.Trim(),
                }
                .Concat(MesRelayTypeEndpoints.Select(endpoint =>
                    string.IsNullOrWhiteSpace(endpoint.WorkStationCode) ? endpoint.ModuleId : endpoint.WorkStationCode.Trim()))
                .GroupBy(code => code, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .FirstOrDefault();
            if (duplicateWorkStationCode is not null)
            {
                ButtonState = SaveButtonState.Failed;
                _notification.Error(string.Format(
                    LanguageManager.Instance["MESR_TypeEndpoint_WorkStationCodeDuplicate"],
                    duplicateWorkStationCode));
                return;
            }

            if (HasMesRelayConfigurationError)
            {
                ButtonState = SaveButtonState.Failed;
                _notification.Error(string.Format(
                    LanguageManager.Instance["MESR_TypeEndpoint_SaveValidationFailed"],
                    LanguageManager.Instance["MESR_SharedTitle"]));
                return;
            }

            ServerConnectionSettings beforeServer = new()
            {
                Enabled = _serverSettings.Enabled,
                BaseUrl = _serverSettings.BaseUrl,
                HubUrl = _serverSettings.HubUrl,
                HeartbeatSeconds = _serverSettings.HeartbeatSeconds,
                ReconnectSeconds = _serverSettings.ReconnectSeconds,
                DeviceDisplayName = _serverSettings.DeviceDisplayName,
                ProductKey = _serverSettings.ProductKey,
                AppKey = _serverSettings.AppKey,
                ApiKey = _serverSettings.ApiKey,
            };

            try
            {
                // 数据库设置
                _connectionSettings.DatabaseType = DatabaseType;
                _connectionSettings.DatabaseConnectionString = DatabaseConnectionString;

                // MES WebApi 设置（三功能独立使能，Token/超时为公共配置）
                _mesApiSettings.DeviceName = (MesDeviceName ?? string.Empty).Trim();
                _mesApiSettings.TestPermitEnabled = MesTestPermitEnabled;
                _mesApiSettings.SendValuesEnabled = MesSendValuesEnabled;
                _mesApiSettings.SendValuesEnableDiskCache = MesSendValuesEnableDiskCache;
                _mesApiSettings.SendValuesCacheDirectory = MesSendValuesCacheDirectory;
                _mesApiSettings.SendValuesAsyncUpload = MesSendValuesAsyncUpload;
                _mesApiSettings.TestUploadEnabled = MesTestUploadEnabled;
                _mesApiSettings.TestUploadEnableDiskCache = MesTestUploadEnableDiskCache;
                _mesApiSettings.TestUploadCacheDirectory = MesTestUploadCacheDirectory;
                _mesApiSettings.TestUploadAsyncUpload = MesTestUploadAsyncUpload;
                _mesApiSettings.TokenUrl = MesTokenUrl;
                _mesApiSettings.ClientId = MesClientId;
                _mesApiSettings.ClientSecret = MesClientSecret;
                _mesApiSettings.SendValuesUrl = MesSendValuesUrl;
                _mesApiSettings.TestPermitUrl = MesTestPermitUrl;
                _mesApiSettings.TestUploadUrl = MesTestUploadUrl;
                _mesApiSettings.AppId = MesAppId;
                _mesApiSettings.TimeoutSeconds = MesTimeoutSeconds;

                // MES 中转站接口上传设置
                _mesRelayApiSettings.Enabled = MesRelayEnabled;
                _mesRelayApiSettings.UploadUrl = (MesRelayUrl ?? string.Empty).Trim();
                _mesRelayApiSettings.StartworkCheckEnabled = MesRelayStartworkCheckEnabled;
                _mesRelayApiSettings.FinishworkEnabled = MesRelayFinishworkEnabled;
                _mesRelayApiSettings.LineCode = (MesRelayLineCode ?? string.Empty).Trim();
                _mesRelayApiSettings.WorkStationCode = string.IsNullOrWhiteSpace(MesRelayWorkStationCode)
                    ? MesRelayEndpointResolver.InternalResistanceModuleId
                    : MesRelayWorkStationCode.Trim();
                _mesRelayApiSettings.TimeoutSeconds = MesRelayTimeoutSeconds <= 0 ? 30 : MesRelayTimeoutSeconds;
                _mesRelayApiSettings.Factory = (MesRelayFactory ?? string.Empty).Trim();

                // 上传失败缓存重发：总开关 + 参数 + 通道白名单（当前只开放 MES 中转站）
                _uploadRetrySettings.Enabled = UploadRetryEnabled;
                _uploadRetrySettings.RetryIntervalSeconds = Math.Clamp(UploadRetryIntervalSeconds, 5, 3600);
                _uploadRetrySettings.MaxAttempts = Math.Clamp(UploadRetryMaxAttempts, 1, 100);
                _uploadRetrySettings.NotifyOnFinalFailure = UploadRetryNotifyOnFinalFailure;
                _uploadRetrySettings.ChannelIds = UploadRetryMesRelayEnabled ? ["MESRelay"] : [];
                _mesRelayApiSettings.AssetNo = (MesRelayAssetNo ?? string.Empty).Trim();
                _mesRelayApiSettings.Stage = (MesRelayStage ?? string.Empty).Trim();
                _mesRelayApiSettings.PnCode = (MesRelayPnCode ?? string.Empty).Trim();
                _mesRelayApiSettings.ModelName = (MesRelayModelName ?? string.Empty).Trim();
                _mesRelayApiSettings.InspectionItem = (MesRelayInspectionItem ?? string.Empty).Trim();
                _mesRelayApiSettings.TypeEndpoints =
                [
                    .. MesRelayTypeEndpoints.Select(endpoint => new MesRelayTypeEndpointSettings
                    {
                        ModuleId = endpoint.ModuleId,
                        Enabled = endpoint.Enabled,
                        StartworkCheckEnabled = endpoint.StartworkCheckEnabled,
                        FinishworkEnabled = endpoint.FinishworkEnabled,
                        LineCode = (endpoint.LineCode ?? string.Empty).Trim(),
                        WorkStationCode = string.IsNullOrWhiteSpace(endpoint.WorkStationCode)
                            ? endpoint.ModuleId
                            : endpoint.WorkStationCode.Trim(),
                        TimeoutSeconds = endpoint.TimeoutSeconds > 0 ? endpoint.TimeoutSeconds : 30,
                        Factory = (endpoint.Factory ?? string.Empty).Trim(),
                        ModelName = (endpoint.ModelName ?? string.Empty).Trim(),
                        AssetNo = (endpoint.AssetNo ?? string.Empty).Trim(),
                        Stage = (endpoint.Stage ?? string.Empty).Trim(),
                        PnCode = (endpoint.PnCode ?? string.Empty).Trim(),
                        InspectionItem = (endpoint.InspectionItem ?? string.Empty).Trim(),
                    }),
                ];

                // IoT WebApi 设置（监控/结果两功能独立使能）
                _iotApiSettings.DeviceName = (IoTDeviceName ?? string.Empty).Trim();
                _iotApiSettings.MonitorEnabled = IoTMonitorEnabled;
                _iotApiSettings.MonitorIntervalSeconds = IoTMonitorIntervalSeconds;
                _iotApiSettings.DataCollectEnabled = IoTDataCollectEnabled;
                _iotApiSettings.DataCollectEnableDiskCache = IoTDataCollectEnableDiskCache;
                _iotApiSettings.DataCollectCacheDirectory = IoTDataCollectCacheDirectory;
                _iotApiSettings.DataCollectAsyncUpload = IoTDataCollectAsyncUpload;
                _iotApiSettings.MonitorUrl = IoTMonitorUrl;
                _iotApiSettings.DataCollectUrl = IoTDataCollectUrl;
                _iotApiSettings.TimeoutSeconds = IoTTimeoutSeconds;

                // 数采平台设置
                _dataSendApiSettings.DeviceName = (DataSendDeviceName ?? string.Empty).Trim();
                _dataSendApiSettings.DataSendEnabled = DataSendEnabled;
                _dataSendApiSettings.DataSendEnableDiskCache = DataSendEnableDiskCache;
                _dataSendApiSettings.DataUrl = DataSendUrl;
                _dataSendApiSettings.TokenUrl = DataSendTokenUrl;
                _dataSendApiSettings.TimeoutSeconds = DataSendTimeoutSeconds;

                // Mqtt 设置
                _mqttSettings.BrokerIp = MqttBrokerIp;
                _mqttSettings.Port = MqttPort;
                _mqttSettings.ConnectTimeoutSeconds = MqttConnectTimeoutSeconds;
                _mqttSettings.ReconnectIntervalSeconds = MqttReconnectIntervalSeconds;
                _mqttSettings.KeepAliveSeconds = MqttKeepAliveSeconds;
                _mqttSettings.Username = MqttUsername;
                _mqttSettings.Password = MqttPassword;
                _mqttSettings.EnableDiskCache = MqttEnableDiskCache;
                _mqttSettings.CacheDirectory = MqttCacheDirectory;
                _mqttSettings.StandardEnabled = MqttStandardEnabled;
                _mqttSettings.StandardDeviceId = MqttStandardDeviceId;
                _mqttSettings.StandardDeviceType = MqttStandardDeviceType;
                _mqttSettings.StandardStationCode = MqttStandardStationCode;
                _mqttSettings.StandardTopic = MqttStandardTopic;
                _mqttSettings.StandardQosLevel = MqttStandardQosLevel;
                _mqttSettings.StandardRetained = MqttStandardRetained;
                _mqttSettings.DongliEnabled = MqttDongliEnabled;
                _mqttSettings.DongliDeviceId = MqttDongliDeviceId;
                _mqttSettings.DongliDeviceType = MqttDongliDeviceType;
                _mqttSettings.DongliStationCode = MqttDongliStationCode;
                _mqttSettings.DongliTopic = MqttDongliTopic;
                _mqttSettings.DongliQosLevel = MqttDongliQosLevel;
                _mqttSettings.DongliRetained = MqttDongliRetained;

                // 服务器连接设置（ST-11）
                _serverSettings.Enabled = ServerEnabled;
                _serverSettings.BaseUrl = ServerBaseUrl;
                _serverSettings.HubUrl = ServerConnectionSettings.NormalizeHubUrl(ServerHubUrl);
                _serverSettings.HeartbeatSeconds = ServerHeartbeatSeconds;
                _serverSettings.ReconnectSeconds = ServerReconnectSeconds;
                _serverSettings.DeviceDisplayName = (ServerDeviceDisplayName ?? string.Empty).Trim();
                string productKey = (ServerProductKey ?? string.Empty).Trim();
                _serverSettings.ProductKey = productKey.Length == 0 ? AppBranchIdentity.Current : productKey;
                _serverSettings.RuntimeIdentifier = ServerClientOptions.CurrentRuntimeIdentifier;
                _serverSettings.AppKey = (ServerAppKey ?? string.Empty).Trim();
                _serverSettings.ApiKey = (ServerApiKey ?? string.Empty).Trim();

                // 依次保存各份配置（任一失败中断并提示）
                if (_configManager != null)
                {
                    await _configManager.SetAsync(_connectionSettings);
                    await _configManager.SetAsync(_mesApiSettings);
                    await _configManager.SetAsync(_mesRelayApiSettings);
                    await _configManager.SetAsync(_iotApiSettings);
                    await _configManager.SetAsync(_mqttSettings);
                    await _configManager.SetAsync(_serverSettings);
                    await _configManager.SetAsync(_dataSendApiSettings);
                    await _configManager.SetAsync(_uploadRetrySettings);
                    // 总开关寄存在软件设置文件里：定点写回单个字段，不覆盖软件设置页其它值
                    await _configManager.UpdateAsync<SoftwareSettings>(s => s.EnableResultUpload = EnableResultUpload);
                }

                // ConfigManager 会抑制自身写盘产生的文件监听，程序内保存不会触发网关热重载；
                // 服务器连接参数变了就主动按新值重连，否则地址/凭据要等下次启动才生效。
                if (_serverGateway is not null && ServerConnectionChanged(beforeServer, _serverSettings))
                {
                    await _serverGateway.ReconnectAsync();
                }

                // 保存成功
                ButtonState = SaveButtonState.Success;
            }
            catch (Exception ex)
            {
                // 日志记录
                AppLogger.Error(LanguageManager.Instance["CSV_SaveFailed"] + ": " + ex.Message, ex, category: LogCategory.Config);
                // 保存失败
                ButtonState = SaveButtonState.Failed;
            }
        }

        private void LoadMesRelayTypeEndpoints(List<MesRelayTypeEndpointSettings>? configuredEndpoints)
        {
            MesRelayTypeEndpoints.Clear();
            foreach (string moduleId in ResolveMesRelayTypeModuleIds())
            {
                MesRelayTypeEndpointSettings? configured = configuredEndpoints?.FirstOrDefault(
                    endpoint => endpoint is not null
                        && string.Equals(endpoint.ModuleId, moduleId, StringComparison.Ordinal));
                string? displayName = ResolveModuleDisplayName(moduleId);
                MesRelayTypeEndpointViewModel editor = new(moduleId, RefreshMesRelayConfigurationError, displayName);
                if (configured is not null)
                {
                    editor.Enabled = configured.Enabled;
                    editor.StartworkCheckEnabled = configured.StartworkCheckEnabled;
                    editor.FinishworkEnabled = configured.FinishworkEnabled;
                    editor.LineCode = configured.LineCode ?? string.Empty;
                    editor.WorkStationCode = string.IsNullOrWhiteSpace(configured.WorkStationCode)
                        ? moduleId
                        : configured.WorkStationCode;
                    editor.TimeoutSeconds = configured.TimeoutSeconds > 0 ? configured.TimeoutSeconds : 30;
                    editor.Factory = configured.Factory ?? string.Empty;
                    editor.ModelName = configured.ModelName ?? string.Empty;
                    editor.AssetNo = configured.AssetNo ?? string.Empty;
                    editor.Stage = configured.Stage ?? string.Empty;
                    editor.PnCode = configured.PnCode ?? string.Empty;
                    editor.InspectionItem = configured.InspectionItem ?? string.Empty;
                }

                MesRelayTypeEndpoints.Add(editor);
            }
        }

        /// <summary>
        /// MesRelay 按模块配置的行只来自模块注册表中的绑定声明；内阻使用顶层兼容字段，不出现在行列表。
        /// 不在 UI 侧保留硬编码回退清单：宿主总会注册绑定解析器，注册表缺位时行列表为空。
        /// </summary>
        private IReadOnlyList<string> ResolveMesRelayTypeModuleIds()
        {
            if (_integrationBindings is not { } bindings)
            {
                return [];
            }

            return [.. bindings
                .GetModuleIds(IntegrationEndpointIds.MesRelay, IntegrationUse.ResultUpload)
                .Where(moduleId => !string.Equals(
                    moduleId,
                    MesRelayEndpointResolver.InternalResistanceModuleId,
                    StringComparison.Ordinal))];
        }

        private string? ResolveModuleDisplayName(string moduleId)
        {
            if (_integrationBindings?.GetDisplayNameKey(moduleId) is not { } displayNameKey)
            {
                return null;
            }

            string displayName = LanguageManager.Instance[displayNameKey];
            return string.Equals(displayName, displayNameKey, StringComparison.Ordinal) ? null : displayName;
        }

        private static bool ServerConnectionChanged(
            ServerConnectionSettings before,
            ServerConnectionSettings after) =>
            before.Enabled != after.Enabled
            || before.HeartbeatSeconds != after.HeartbeatSeconds
            || before.ReconnectSeconds != after.ReconnectSeconds
            || !string.Equals(before.BaseUrl, after.BaseUrl, StringComparison.Ordinal)
            || !string.Equals(before.HubUrl, after.HubUrl, StringComparison.Ordinal)
            || !string.Equals(before.DeviceDisplayName, after.DeviceDisplayName, StringComparison.Ordinal)
            || !string.Equals(before.ProductKey, after.ProductKey, StringComparison.Ordinal)
            || !string.Equals(before.AppKey, after.AppKey, StringComparison.Ordinal)
            || !string.Equals(before.ApiKey, after.ApiKey, StringComparison.Ordinal);
    }
}
