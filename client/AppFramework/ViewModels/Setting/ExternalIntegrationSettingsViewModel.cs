using System.Collections.ObjectModel;
using System.ComponentModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module;
using AppFramework.Module.Integration;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>外部接口页左侧端点项（目录驱动：新增端点 Provider 即出现在列表）。</summary>
    public sealed class ExternalEndpointItem
    {
        public ExternalEndpointItem(IntegrationEndpointInfo endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);

            EndpointId = endpoint.EndpointId;
            DisplayName = LanguageManager.Instance[endpoint.DisplayNameKey];
            Protocol = endpoint.Protocol;
            SupportsModuleScopedSettings = endpoint.SupportsModuleScopedSettings;
            Operations = endpoint.Operations
                .Select(operation => new ExternalOperationItem(operation))
                .ToArray();
            OperationsSummary = string.Join(" · ", Operations.Select(operation => operation.OperationKey));
        }

        /// <summary>端点标识（与模块描述符绑定声明一致）。</summary>
        public string EndpointId { get; }

        /// <summary>端点显示名（国际化）。</summary>
        public string DisplayName { get; }

        /// <summary>协议（Http / Mqtt）。</summary>
        public string Protocol { get; }

        /// <summary>是否支持按模块独立配置（如 MES 中转站）。</summary>
        public bool SupportsModuleScopedSettings { get; }

        /// <summary>按模块配置能力的展示文案。</summary>
        public string ScopedText => SupportsModuleScopedSettings
            ? LanguageManager.Instance["EIS_ScopedPerModule"]
            : LanguageManager.Instance["EIS_ScopedGlobal"];

        /// <summary>端点操作表。</summary>
        public IReadOnlyList<ExternalOperationItem> Operations { get; }

        /// <summary>操作标识摘要（列表副标题）。</summary>
        public string OperationsSummary { get; }
    }

    /// <summary>端点下的单个操作（诊断展示用）。</summary>
    public sealed class ExternalOperationItem
    {
        public ExternalOperationItem(IntegrationOperationInfo operation)
        {
            OperationKey = operation.OperationKey;
            Category = operation.Category switch
            {
                IntegrationApiCategory.Validation => LanguageManager.Instance["EIS_OpCategoryValidation"],
                IntegrationApiCategory.Upload => LanguageManager.Instance["EIS_OpCategoryUpload"],
                IntegrationApiCategory.DataProvider => LanguageManager.Instance["EIS_OpCategoryDataProvider"],
                _ => operation.Category.ToString(),
            };
            Method = operation.Method;
            Path = operation.Path;
        }

        public string OperationKey { get; }
        public string Category { get; }
        public string Method { get; }
        public string Path { get; }
    }

    /// <summary>模块绑定行：模块 × 声明的端点用途（只读展示，事实源为描述符）。</summary>
    public sealed class ExternalModuleBindingRow
    {
        public ExternalModuleBindingRow(string moduleId, string moduleName, string bindingsText)
        {
            ModuleId = moduleId;
            ModuleName = moduleName;
            BindingsText = bindingsText;
        }

        public string ModuleId { get; }
        public string ModuleName { get; }
        public string BindingsText { get; }
    }

    /// <summary>
    /// 外部接口设置页：端点列表（目录驱动）+ 各端点编辑卡片 + 模块绑定/诊断。
    /// 编辑与落盘仍复用 <see cref="ConnectionSettingViewModel"/>（连接设置页共用同一单例），
    /// 本页只负责分区与导航，不复制保存逻辑。
    /// </summary>
    public sealed class ExternalIntegrationSettingsViewModel : ViewModelBase
    {
        private readonly IIntegrationEndpointCatalog _catalog;
        private readonly ITestModuleRegistry _modules;
        private string _selectedEndpointId;

        public ExternalIntegrationSettingsViewModel(
            ConnectionSettingViewModel settings,
            IIntegrationEndpointCatalog catalog,
            ITestModuleRegistry modules)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _modules = modules ?? throw new ArgumentNullException(nameof(modules));

            Endpoints = _catalog.Endpoints
                .Select(endpoint => new ExternalEndpointItem(endpoint))
                .ToArray();
            ModuleBindings = BuildModuleBindings();
            _selectedEndpointId = Endpoints.FirstOrDefault()?.EndpointId ?? string.Empty;

            // 迁入的卡片仍绑定 Settings 的计算属性（缓存目录可见性等），转发变更以驱动 XAML 刷新
            Settings.PropertyChanged += OnSettingsPropertyChanged;
        }

        /// <summary>设置数据源（与连接设置页共用单例；命令/按钮态直接委托）。</summary>
        public ConnectionSettingViewModel Settings { get; }

        /// <summary>全部端点（目录顺序）。</summary>
        public IReadOnlyList<ExternalEndpointItem> Endpoints { get; }

        /// <summary>模块绑定矩阵（模块 → 声明用途）。</summary>
        public IReadOnlyList<ExternalModuleBindingRow> ModuleBindings { get; }

        /// <summary>当前选中的端点标识。</summary>
        public string SelectedEndpointId
        {
            get => _selectedEndpointId;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedEndpointId, value);
                this.RaisePropertyChanged(nameof(SelectedEndpoint));
            }
        }

        /// <summary>当前选中的端点。</summary>
        public ExternalEndpointItem? SelectedEndpoint
            => Endpoints.FirstOrDefault(endpoint =>
                string.Equals(endpoint.EndpointId, SelectedEndpointId, StringComparison.Ordinal));

        #region 迁入卡片的转发属性（与 ConnectionSettingViewModel 同名）

        public bool ShowSendValuesCacheDirectory => Settings.ShowSendValuesCacheDirectory;

        public bool ShowTestUploadCacheDirectory => Settings.ShowTestUploadCacheDirectory;

        public bool ShowDataCollectCacheDirectory => Settings.ShowDataCollectCacheDirectory;

        public ObservableCollection<MesRelayTypeEndpointViewModel> MesRelayTypeEndpoints => Settings.MesRelayTypeEndpoints;

        public bool HasMesRelayConfigurationError => Settings.HasMesRelayConfigurationError;

        public string MesRelayConfigurationError => Settings.MesRelayConfigurationError;

        #endregion

        private IReadOnlyList<ExternalModuleBindingRow> BuildModuleBindings()
        {
            List<ExternalModuleBindingRow> rows = [];
            foreach (ITestModuleDescriptor module in _modules.Modules)
            {
                List<string> parts = [];
                foreach (ModuleIntegrationBinding binding in module.IntegrationBindings ?? [])
                {
                    if (binding is null || string.IsNullOrWhiteSpace(binding.EndpointId))
                    {
                        continue;
                    }

                    string endpointName = _catalog.Find(binding.EndpointId) is { } endpoint
                        ? LanguageManager.Instance[endpoint.DisplayNameKey]
                        : binding.EndpointId;
                    parts.Add($"{endpointName}: {FormatUses(binding.Uses)}");
                }

                rows.Add(new ExternalModuleBindingRow(
                    module.ModuleId,
                    LanguageManager.Instance[module.DisplayNameKey],
                    parts.Count == 0 ? LanguageManager.Instance["EIS_NoIntegrationBinding"] : string.Join("；", parts)));
            }

            return rows;
        }

        private static string FormatUses(IntegrationUse uses)
        {
            List<string> names = [];
            if ((uses & IntegrationUse.PreTestValidation) != 0)
            {
                names.Add(LanguageManager.Instance["EIS_UsePreTestValidation"]);
            }

            if ((uses & IntegrationUse.ResultUpload) != 0)
            {
                names.Add(LanguageManager.Instance["EIS_UseResultUpload"]);
            }

            return names.Count == 0 ? uses.ToString() : string.Join("/", names);
        }

        private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(ConnectionSettingViewModel.ShowSendValuesCacheDirectory):
                    this.RaisePropertyChanged(nameof(ShowSendValuesCacheDirectory));
                    break;
                case nameof(ConnectionSettingViewModel.ShowTestUploadCacheDirectory):
                    this.RaisePropertyChanged(nameof(ShowTestUploadCacheDirectory));
                    break;
                case nameof(ConnectionSettingViewModel.ShowDataCollectCacheDirectory):
                    this.RaisePropertyChanged(nameof(ShowDataCollectCacheDirectory));
                    break;
                case nameof(ConnectionSettingViewModel.MesRelayConfigurationError):
                case nameof(ConnectionSettingViewModel.HasMesRelayConfigurationError):
                    this.RaisePropertyChanged(nameof(MesRelayConfigurationError));
                    this.RaisePropertyChanged(nameof(HasMesRelayConfigurationError));
                    break;
            }
        }
    }
}
