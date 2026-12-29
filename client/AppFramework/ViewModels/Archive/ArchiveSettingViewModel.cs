using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Legacy;
using AppFramework.Data.Processing.Models;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Module;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.Service.Profile.Serialization;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 档案管理 ViewModel：左侧档案列表（新建/复制/删除/导入/导出）+
    /// 右侧编辑区（基本信息/测试参数/数据链；后两页按模块能力显隐：
    /// 段编辑器缺失隐藏测试参数页，模块无数据源（无图表检测需求）隐藏数据链页）。
    /// 编辑始终基于缓存档案的深拷贝副本，保存时整体落盘
    /// （GetProfile 返回缓存实例引用，直接绑定编辑会污染缓存）。
    /// </summary>
    public class ArchiveSettingViewModel : ViewModelBase
    {
        private readonly IProfileManager _profileManager;
        private readonly IDataProcessingToolRegistry _toolRegistry;
        private readonly ITestModuleRegistry? _moduleRegistry;
        private readonly INotificationService _notification;
        private readonly SysSharedResources? _sharedResources;

        /// <summary>进入编辑的档案副本（深拷贝，保存时整体落盘）</summary>
        private TestProfile _editingProfile = new();

        /// <summary>编辑副本对应的原档案名（保存重命名时用于排除自身查重）</summary>
        private string _loadedProfileName = string.Empty;

        private bool _suppressDirty;
        private bool _isDirty;
        private bool _isEditing;
        private bool _isCreating;

        /// <summary>内部重载列表期间抑制选中变更确认（清空集合会触发列表控件回写 SelectedItem）</summary>
        private bool _suppressSelectionConfirm;

        /// <summary>列表多选集合（由视图 SelectionChanged 回传，供多档案批量导出使用）</summary>
        private IReadOnlyList<ArchiveListItemViewModel> _selectedProfiles = [];

        #region 档案列表

        /// <summary>档案列表（轻量展示项）</summary>
        public ObservableCollection<ArchiveListItemViewModel> Profiles { get; } = [];

        private ArchiveListItemViewModel? _selectedItem;
        /// <summary>
        /// 列表选中项：切换时若有未保存修改先确认，取消则回弹选中项
        /// </summary>
        public ArchiveListItemViewModel? SelectedItem
        {
            get => _selectedItem;
            set
            {
                ArchiveListItemViewModel? old = _selectedItem;
                if (ReferenceEquals(value, old))
                {
                    return;
                }

                // 内部重载列表（保存/刷新/导入/删除）引起的选中回写：
                // 仅同步选中记录，不弹放弃确认、不重载编辑区（编辑态由调用方接管）
                if (_suppressSelectionConfirm)
                {
                    _selectedItem = value;
                    this.RaisePropertyChanged(nameof(SelectedItem));
                    return;
                }

                // 切换前确认放弃未保存修改（新档案/复制档案未保存同样处理）
                if (IsDirty && !ConfirmDiscardChanges())
                {
                    this.RaisePropertyChanged(nameof(SelectedItem));
                    return;
                }

                _selectedItem = value;
                this.RaisePropertyChanged(nameof(SelectedItem));

                if (value is not null)
                {
                    TestProfile? profile = _profileManager.GetProfile(value.Name);
                    if (profile is not null)
                    {
                        LoadForEdit(DeepClone(profile), profile.ProfileName);
                    }
                }
            }
        }

        /// <summary>空列表提示（无任何档案；与「筛选无命中」区分）</summary>
        public bool HasNoProfile => Profiles.Count == 0;

        /// <summary>档案列表视图（在 Profiles 全量源上按名称模糊 + 测试模块筛选，DataGrid 绑定此视图）</summary>
        public ListCollectionView ProfileView { get; private set; } = null!;

        /// <summary>「全部模块」筛选项的哨兵 TypeId（真实模块 ID 不会取此值）</summary>
        private const string AllModulesMarker = "*";

        private string _nameFilterText = string.Empty;
        /// <summary>档案名称模糊筛选文本（实时）</summary>
        public string NameFilterText
        {
            get => _nameFilterText;
            set
            {
                if (value == _nameFilterText)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _nameFilterText, value);
                ApplyFilter();
            }
        }

        private string _selectedModuleFilterId = AllModulesMarker;
        /// <summary>测试模块筛选（AllModulesMarker 表示全部）</summary>
        public string SelectedModuleFilterId
        {
            get => _selectedModuleFilterId;
            set
            {
                if (value == _selectedModuleFilterId)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _selectedModuleFilterId, value);
                ApplyFilter();
            }
        }

        /// <summary>模块筛选候选（「全部」 + 各测试模块）</summary>
        public IReadOnlyList<PluginTypeOption> ModuleFilterOptions { get; private set; } = [];

        /// <summary>当前筛选后是否有可见行</summary>
        public bool HasFilterResult => ProfileView.Cast<object>().Any();

        /// <summary>列表区是否为空（无档案或筛选无命中，驱动空态遮罩）</summary>
        public bool IsListEmpty => !HasFilterResult;

        /// <summary>筛选无命中（有档案但当前条件将其全部过滤掉）</summary>
        public bool HasNoFilterResult => Profiles.Count > 0 && !HasFilterResult;

        /// <summary>空态提示文本（区分「暂无档案」与「未找到匹配」）</summary>
        public string EmptyStateText => Profiles.Count == 0
            ? LanguageManager.Instance["ARC_NoSelection"]
            : LanguageManager.Instance["ARC_NoMatch"];

        private DispatcherTimer? _pendingFilterRefresh;

        /// <summary>
        /// 按当前筛选条件刷新视图并联动空态/计数相关通知。
        /// DataGrid 处于新增行或编辑单元格事务中时禁止 DeferRefresh/Refresh，
        /// 否则抛「在 AddNew 或 EditItem 事务过程中不允许 DeferRefresh」；此时延后到事务结束后再刷新。
        /// </summary>
        private void ApplyFilter()
        {
            if (ProfileView is System.ComponentModel.IEditableCollectionView editable
                && (editable.IsAddingNew || editable.IsEditingItem))
            {
                ScheduleDeferredFilterRefresh();
                RaiseFilterState();
                return;
            }

            _pendingFilterRefresh?.Stop();
            ProfileView.Refresh();
            RaiseFilterState();
        }

        private void ScheduleDeferredFilterRefresh()
        {
            if (_pendingFilterRefresh is not null)
            {
                return;
            }

            _pendingFilterRefresh = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _pendingFilterRefresh.Tick += (_, _) =>
            {
                if (ProfileView is System.ComponentModel.IEditableCollectionView editable
                    && (editable.IsAddingNew || editable.IsEditingItem))
                {
                    return;
                }

                _pendingFilterRefresh?.Stop();
                _pendingFilterRefresh = null;
                ApplyFilter();
            };
            _pendingFilterRefresh.Start();
        }

        private void RaiseFilterState()
        {
            this.RaisePropertyChanged(nameof(HasNoProfile));
            this.RaisePropertyChanged(nameof(HasFilterResult));
            this.RaisePropertyChanged(nameof(IsListEmpty));
            this.RaisePropertyChanged(nameof(HasNoFilterResult));
            this.RaisePropertyChanged(nameof(EmptyStateText));
        }

        /// <summary>单条档案是否匹配当前筛选（名称模糊包含 + 模块精确）</summary>
        private bool MatchesFilter(ArchiveListItemViewModel item)
        {
            string keyword = NameFilterText.Trim();
            if (keyword.Length > 0
                && item.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            if (_selectedModuleFilterId != AllModulesMarker
                && !string.Equals(item.ModuleId, _selectedModuleFilterId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        /// <summary>当前多选数量（编辑单选约束、复制/删除批量可用性判定）</summary>
        public int SelectedCount => _selectedProfiles.Count;

        /// <summary>由视图回传当前多选集合（多档案复制/删除/导出用；单选时含唯一一项）</summary>
        public void UpdateSelectedProfiles(IReadOnlyList<ArchiveListItemViewModel>? items)
        {
            _selectedProfiles = items ?? [];
            this.RaisePropertyChanged(nameof(SelectedCount));
        }

        #endregion

        #region 编辑态

        /// <summary>编辑中的档案副本（数据链编辑器绑定其 Pipeline）</summary>
        public TestProfile EditingProfile
        {
            get => _editingProfile;
            private set => this.RaiseAndSetIfChanged(ref _editingProfile, value);
        }

        /// <summary>存在未保存修改（标题栏圆点标记）</summary>
        public bool IsDirty
        {
            get => _isDirty;
            private set => this.RaiseAndSetIfChanged(ref _isDirty, value);
        }

        /// <summary>是否处于档案编辑区（true=档案编辑区）</summary>
        public bool IsEditing
        {
            get => _isEditing;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isEditing, value);
                this.RaisePropertyChanged(nameof(IsManagementVisible));
            }
        }

        /// <summary>是否处于新建档案区（页内内联，与编辑区/管理区互斥）</summary>
        public bool IsCreating
        {
            get => _isCreating;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isCreating, value);
                this.RaisePropertyChanged(nameof(IsManagementVisible));
            }
        }

        /// <summary>是否处于档案管理区（非编辑且非新建，驱动管理区显隐）</summary>
        public bool IsManagementVisible => !_isEditing && !_isCreating;

        private GraphEditorViewModel? _graphEditor;
        /// <summary>数据链图编辑器（随编辑档案重建，直接操作副本内 DataGraph）</summary>
        public GraphEditorViewModel? GraphEditor
        {
            get => _graphEditor;
            private set => this.RaiseAndSetIfChanged(ref _graphEditor, value);
        }

        #endregion

        #region 基本信息

        private string _profileName = string.Empty;
        /// <summary>档案名称（唯一键，同时作为文件名）</summary>
        public string ProfileName
        {
            get => _profileName;
            set => Set(ref _profileName, value);
        }

        private string _description = string.Empty;
        /// <summary>档案描述</summary>
        public string Description
        {
            get => _description;
            set => Set(ref _description, value);
        }

        /// <summary>创建时间（只读显示）</summary>
        public DateTime CreatedAt => _editingProfile.CreatedAt;

        /// <summary>修改时间（只读显示）</summary>
        public DateTime ModifiedAt => _editingProfile.ModifiedAt;

        /// <summary>版本号（只读显示）</summary>
        public int Version => _editingProfile.Version;

        /// <summary>创建时间显示文本</summary>
        public string CreatedAtText => _editingProfile.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss");

        /// <summary>修改时间显示文本</summary>
        public string ModifiedAtText => _editingProfile.ModifiedAt.ToString("yyyy-MM-dd HH:mm:ss");

        /// <summary>版本显示文本</summary>
        public string VersionText => $"v{_editingProfile.Version}";

        private bool _savedValueRoundingEnable = true;
        /// <summary>
        /// 浮点数精度开关（默认开启；开启后测试结果的浮点值按 <see cref="SavedValueDecimalPlaces"/> 做 Math.Round 再落库/落盘/上传）
        /// </summary>
        public bool SavedValueRoundingEnable
        {
            get => _savedValueRoundingEnable;
            set => Set(ref _savedValueRoundingEnable, value);
        }

        private int _savedValueDecimalPlaces = SavedValueRounding.DefaultDecimalPlaces;
        /// <summary>浮点数小数位数（默认 5 位；取值范围 0..20，与 <see cref="SavedValueRounding"/> 一致）</summary>
        public int SavedValueDecimalPlaces
        {
            get => _savedValueDecimalPlaces;
            set => Set(ref _savedValueDecimalPlaces, value);
        }

        /// <summary>「浮点数精度」标签文案（语言切换时重算）</summary>
        public string SavedValueRoundingTitle => LanguageManager.Instance["ARC_SavedValueRounding"];

        /// <summary>「小数位数」文案（语言切换时重算）</summary>
        public string SavedValueDecimalPlacesLabel => LanguageManager.Instance["ARC_SavedValueDecimalPlaces"];

        private string _serialNumberRule = string.Empty;
        /// <summary>序列号校验规则（全模块通用；空 = 不校验）</summary>
        public string SerialNumberRule
        {
            get => _serialNumberRule;
            set => Set(ref _serialNumberRule, value);
        }

        private bool _serialNumberRuleRegexEnable;
        /// <summary>规则模式：true = 正则表达式；false = 通配符（等长匹配，* 任意字符）</summary>
        public bool SerialNumberRuleRegexEnable
        {
            get => _serialNumberRuleRegexEnable;
            set
            {
                Set(ref _serialNumberRuleRegexEnable, value);
                this.RaisePropertyChanged(nameof(SerialNumberRuleModeText));
            }
        }

        /// <summary>当前规则模式文案（语言切换时重算）</summary>
        public string SerialNumberRuleModeText => LanguageManager.Instance[
            SerialNumberRuleRegexEnable ? "ARC_SerialRuleRegex" : "ARC_SerialRuleWildcard"];

        #endregion

        #region 新建档案（页内内联）

        /// <summary>可选测试模块下拉候选（TypeId=ModuleId，DisplayName 随语言切换刷新）</summary>
        public IReadOnlyList<PluginTypeOption> ModuleOptions { get; private set; } = [];

        private string _newProfileName = string.Empty;
        /// <summary>新建区：档案名称</summary>
        public string NewProfileName
        {
            get => _newProfileName;
            set => this.RaiseAndSetIfChanged(ref _newProfileName, value);
        }

        private string _newProfileDescription = string.Empty;
        /// <summary>新建区：档案描述</summary>
        public string NewProfileDescription
        {
            get => _newProfileDescription;
            set => this.RaiseAndSetIfChanged(ref _newProfileDescription, value);
        }

        private string _newProfileModuleId = string.Empty;
        /// <summary>新建区：所选测试模块（ComboBox SelectedValue，SelectedValuePath=TypeId）</summary>
        public string NewProfileModuleId
        {
            get => _newProfileModuleId;
            set => this.RaiseAndSetIfChanged(ref _newProfileModuleId, value);
        }

        /// <summary>当前编辑档案的归属测试模块显示名（只读，编辑页不可改）</summary>
        public string ModuleDisplayName
        {
            get
            {
                string id = _editingProfile.ModuleId;
                if (string.IsNullOrEmpty(id))
                {
                    return string.Empty;
                }

                ITestModuleDescriptor? module = _moduleRegistry?.Get(id);
                return module is not null ? LanguageManager.Instance[module.DisplayNameKey] : id;
            }
        }

        #endregion

        #region 模块档案段编辑器

        /// <summary>当前档案的模块段编辑器实例（按档案归属模块的描述符 ProfileSectionEditor 反射创建；无则为 null）</summary>
        private IProfileSectionEditor? _sectionEditor;

        /// <summary>ContentControl 数据源：模块段编辑器 ViewModel（隐式 DataTemplate 渲染对应 View）</summary>
        public object? SectionEditor => _sectionEditor;

        /// <summary>模块声明或解析得到的档案段编辑 View 类型（宿主优先按显式类型创建视图，避免隐式模板查找失败）。</summary>
        public Type? SectionEditorViewType { get; private set; }

        /// <summary>是否贡献了模块档案段编辑器（决定「测试参数」页是否可见）</summary>
        public bool HasModuleSectionEditor => _sectionEditor is not null;

        /// <summary>
        /// 数据链编辑页是否可用（模块声明了数据源 = 有图表检测需求；无数据源的模块隐藏该页）。
        /// 按当前编辑档案归属模块解析（与 GraphEditor 数据源候选同一口径）。
        /// </summary>
        public bool HasDataGraph => ResolveModule(_editingProfile)?.DataSources.Count > 0;

        /// <summary>
        /// 当前编辑档案归属的模块描述符（按模块扩展点分派的场景使用，如批量导出能力
        /// <c>ICaseCurveAdapter</c> 的发现：<c>EditingModule as ICaseCurveAdapter</c>）。
        /// 未匹配到模块时为 null。
        /// </summary>
        public ITestModuleDescriptor? EditingModule => ResolveModule(_editingProfile);

        private int _selectedTabIndex;

        /// <summary>
        /// 编辑区当前页签索引（与 TabControl.SelectedIndex 双向同步）。
        /// 装载新档案时由 <see cref="LoadForEdit"/> 复位为 0：编辑区控件常驻不重建，沿用上次停留的
        /// 索引可能落在已被隐藏的页签上（后两页按模块能力显隐），而隐藏项仍占住选中索引，
        /// 表现为整个内容区空白且没有选中标签头。
        /// </summary>
        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set => this.RaiseAndSetIfChanged(ref _selectedTabIndex, value);
        }

        /// <summary>
        /// 按档案归属模块创建段编辑器并载入现有段；changed 回调复用 <see cref="MarkDirty"/>
        /// （装载期 _suppressDirty 抑制，避免回拨）。返回更新后的段实例写回档案。
        /// </summary>
        private IProfileSectionEditor? CreateSectionEditor(TestProfile profile)
        {
            SectionEditorViewType = null;
            ProfileSectionEditorDescriptor? descriptor = ResolveModule(profile)?.ProfileSectionEditor;
            if (descriptor is null)
            {
                return null;
            }

            try
            {
                if (Activator.CreateInstance(descriptor.ViewModelType) is not IProfileSectionEditor editor)
                {
                    AppLogger.Error(
                        $"模块 {profile.ModuleId} 的档案段编辑器类型 {descriptor.ViewModelType.FullName} 未实现 IProfileSectionEditor",
                        "Archive", category: LogCategory.Data);
                    return null;
                }

                // 段缺失（遗留档案补段）时先以编辑器默认段承接，保证装载的即最终值
                IModuleProfileSection? section = profile.ModuleSection ?? editor.Section;
                editor.Load(section, MarkDirty);
                if (editor is IGraphAwareProfileSectionEditor graphAware)
                {
                    graphAware.AttachDataGraph(profile.DataGraph, MarkDirty);
                }
                editor.ApplyRuntimeContext(
                    _sharedResources?.NowLoginUser?.UserName ?? string.Empty,
                    AppInfoStore.Current.Version);
                profile.ModuleSection = editor.Section;
                SectionEditorViewType = descriptor.ViewType;
                return editor;
            }
            catch (Exception ex)
            {
                AppLogger.Error(
                    $"创建模块 {profile.ModuleId} 的档案段编辑器失败：{ex.Message}", ex, "Archive", category: LogCategory.Data);
                return null;
            }
        }

        /// <summary>外部保存/删除档案后刷新列表（不覆盖正在编辑的副本，也不重建编辑区）。</summary>
        private void OnProfilesChanged(object? sender, EventArgs e)
        {
            void Reload()
            {
                try
                {
                    ReloadProfiles();
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"刷新档案列表失败：{ex.Message}", ex, "Archive", category: LogCategory.Data);
                }
            }

            System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(Reload);
            }
            else
            {
                Reload();
            }
        }

        /// <summary>
        /// 向导导入老档案时把其测试参数同步进当前档案段（写段实例并标脏，保存时随档案整体落盘）。
        /// 无段编辑器（模块未提供「测试参数」页）时返回 false，向导只建数据链。
        /// </summary>
        private bool ImportLegacyTestParameters(LegacyArchiveTestParameters parameters)
            => _sectionEditor?.ImportLegacyTestParameters(parameters) == true;

        #endregion


        #region 权限

        private readonly ObservableAsPropertyHelper<bool> _canNew;
        /// <summary>允许新建</summary>
        public bool CanNew => _canNew.Value;

        private readonly ObservableAsPropertyHelper<bool> _canDelete;
        /// <summary>允许删除</summary>
        public bool CanDelete => _canDelete.Value;

        private readonly ObservableAsPropertyHelper<bool> _canSave;
        /// <summary>允许保存</summary>
        public bool CanSave => _canSave.Value;

        private readonly ObservableAsPropertyHelper<bool> _canImport;
        /// <summary>允许导入</summary>
        public bool CanImport => _canImport.Value;

        private readonly ObservableAsPropertyHelper<bool> _canExport;
        /// <summary>允许导出</summary>
        public bool CanExport => _canExport.Value;

        #endregion

        #region 命令

        /// <summary>刷新档案列表</summary>
        public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }

        /// <summary>新建档案（进编辑态不落盘，保存时才写入）</summary>
        public ReactiveCommand<RxVoid, RxVoid> NewCommand { get; }

        /// <summary>复制选中档案（支持多条，副本直接落盘不进编辑区）</summary>
        public ReactiveCommand<RxVoid, RxVoid> DuplicateCommand { get; }

        /// <summary>删除选中档案（支持多选批量；无多选时回退当前单选）</summary>
        public ReactiveCommand<RxVoid, RxVoid> DeleteCommand { get; }

        /// <summary>保存编辑中的档案</summary>
        public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }

        /// <summary>从 JSON 文件导入档案</summary>
        public ReactiveCommand<RxVoid, RxVoid> ImportCommand { get; }

        /// <summary>导出选中档案到 JSON 文件</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportCommand { get; }

        /// <summary>放弃未保存修改，把编辑区回退为所选档案的已保存值</summary>
        public ReactiveCommand<RxVoid, RxVoid> ResetCommand { get; }

        /// <summary>进入选中档案的编辑区（工具栏编辑按钮）；无选中时不可用。双击行走 <see cref="EditProfile"/>，不受此可用性限制</summary>
        public ReactiveCommand<RxVoid, RxVoid> EditCommand { get; }

        /// <summary>返回档案管理区（有未保存修改时先确认放弃）</summary>
        public ReactiveCommand<RxVoid, RxVoid> BackCommand { get; }

        /// <summary>确认新建：校验后创建档案并进入编辑态（不落盘）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ConfirmCreateCommand { get; }

        /// <summary>取消新建：返回档案管理区，不落盘</summary>
        public ReactiveCommand<RxVoid, RxVoid> CancelCreateCommand { get; }

        private SaveButtonState _buttonState = SaveButtonState.Default;
        /// <summary>保存按钮提交状态（与底部 SettingActionBar 双向联动，成功后自动复位）</summary>
        public SaveButtonState ButtonState
        {
            get => _buttonState;
            set => this.RaiseAndSetIfChanged(ref _buttonState, value);
        }

        #endregion

        /// <summary>默认模块（注册表首项；未注册模块时 null，行为退化为无模块声明）</summary>
        private ITestModuleDescriptor? DefaultModule => _moduleRegistry?.Modules.FirstOrDefault();

        /// <summary>按档案归属模块解析描述符（空/未知 ModuleId 回退首个模块，兼容旧档案）</summary>
        private ITestModuleDescriptor? ResolveModule(TestProfile profile)
            => _moduleRegistry is null ? null : _moduleRegistry.ResolveOrDefault(profile.ModuleId);

        /// <summary>
        /// 创建档案管理 ViewModel。
        /// </summary>
        /// <param name="profileManager">档案管理器（CRUD 与变更事件源）</param>
        /// <param name="permissionService">按钮权限服务</param>
        /// <param name="toolRegistry">数据处理工具注册表（数据链编辑器工具候选）</param>
        /// <param name="moduleRegistry">测试模块注册表（数据链数据源清单按档案归属模块解析）</param>
        public ArchiveSettingViewModel(IProfileManager profileManager, IPermissionService permissionService,
            IDataProcessingToolRegistry toolRegistry, ITestModuleRegistry moduleRegistry, INotificationService notification,
            SysSharedResources? sharedResources = null)
        {
            _profileManager = profileManager;
            _toolRegistry = toolRegistry;
            _moduleRegistry = moduleRegistry;
            _notification = notification;
            _sharedResources = sharedResources;
            _profileManager.ProfilesChanged += OnProfilesChanged;

            RefreshCommand = ReactiveCommand.Create(ReloadProfiles);
            NewCommand = ReactiveCommand.Create(CreateNewProfile);
            DuplicateCommand = ReactiveCommand.Create(DuplicateSelectedProfile);
            DeleteCommand = ReactiveCommand.Create(DeleteSelectedProfiles);
            SaveCommand = ReactiveCommand.Create(SaveEditingProfile);
            ImportCommand = ReactiveCommand.Create(ImportProfile);
            ExportCommand = ReactiveCommand.Create(ExportSelectedProfile);
            ResetCommand = ReactiveCommand.Create(ResetEditingProfile);
            EditCommand = ReactiveCommand.Create(EnterEditSelected,
                this.WhenAnyValue(x => x.SelectedCount, (Func<int, bool>)(c => c >= 1)));
            BackCommand = ReactiveCommand.Create(BackToManagement);
            ConfirmCreateCommand = ReactiveCommand.Create(ConfirmCreate);
            CancelCreateCommand = ReactiveCommand.Create(CancelCreate);

            // 测试模块候选（启动时固定，与 HardwareSetting 同源 PluginTypeOption，随语言自刷新）
            ModuleOptions = (_moduleRegistry?.Modules ?? [])
                .Select(m => new PluginTypeOption(m.ModuleId, m.DisplayNameKey))
                .ToList();
            // 模块筛选候选：首项「全部」+ 各测试模块
            ModuleFilterOptions = [new PluginTypeOption(AllModulesMarker, "ARC_FilterAllModules"), .. ModuleOptions];
            // 列表视图：在 Profiles 全量源上挂筛选谓词（DataGrid 绑定此视图，Profiles 仍为增删改的唯一数据源）
            ProfileView = new ListCollectionView(Profiles)
            {
                Filter = o => o is ArchiveListItemViewModel item && MatchesFilter(item)
            };
            // 语言切换时重算编辑页模块显示名
            LanguageChanged.Subscribe(_ => this.RaisePropertyChanged(nameof(ModuleDisplayName)));
            // 语言切换时重算浮点数精度的标签文案
            LanguageChanged.Subscribe(_ =>
            {
                this.RaisePropertyChanged(nameof(SavedValueRoundingTitle));
                this.RaisePropertyChanged(nameof(SavedValueDecimalPlacesLabel));
                this.RaisePropertyChanged(nameof(SerialNumberRuleModeText));
            });

            _canNew = permissionService.ObservePermission(PermissionType.AddNewButton)
                .ToProperty(this, x => x.CanNew);
            _canDelete = permissionService.ObservePermission(PermissionType.DeleteButton)
                .ToProperty(this, x => x.CanDelete);
            _canSave = permissionService.ObservePermission(PermissionType.SaveButton)
                .ToProperty(this, x => x.CanSave);
            _canImport = permissionService.ObservePermission(PermissionType.ImportButton)
                .ToProperty(this, x => x.CanImport);
            _canExport = permissionService.ObservePermission(PermissionType.ExportButton)
                .ToProperty(this, x => x.CanExport);

            // 初始空编辑器（未选档案时数据链 Tab 可用；数据源候选取默认模块声明）
            _graphEditor = new GraphEditorViewModel(
                _editingProfile.DataGraph, _toolRegistry, NotifyPipelineModified, DefaultModule?.DataSources,
                _editingProfile.ProfileName, DefaultModule?.LegacyImportMapping)
            {
                ImportLegacyTestParameters = ImportLegacyTestParameters
            };

            ReloadProfiles();
        }

        #region 列表操作

        /// <summary>
        /// 重载档案列表（保留当前选中；选中项已不存在时清空选中）。
        /// 重载期间抑制选中变更确认：清空集合会触发列表控件回写
        /// SelectedItem=null（内部行为，不应弹"放弃修改"确认）。
        /// </summary>
        private void ReloadProfiles()
        {
            string? selectedName = _selectedItem?.Name;

            _suppressSelectionConfirm = true;
            try
            {
                Profiles.Clear();
                foreach (string name in _profileManager.GetAllProfileNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    TestProfile? profile = _profileManager.GetProfile(name);
                    if (profile is null)
                    {
                        continue;
                    }

                    Profiles.Add(new ArchiveListItemViewModel
                    {
                        Name = profile.ProfileName,
                        Description = profile.Description,
                        ModuleId = profile.ModuleId,
                        ModuleText = ResolveModuleText(profile.ModuleId),
                        ModifiedAt = profile.ModifiedAt,
                        Version = profile.Version
                    });
                }
                this.RaisePropertyChanged(nameof(HasNoProfile));
                ApplyFilter();

                // 恢复选中（档案已删除时不回选）
                if (selectedName is not null)
                {
                    ArchiveListItemViewModel? item = Profiles.FirstOrDefault(p => p.Name == selectedName);
                    if (item is not null)
                    {
                        _selectedItem = item;
                        this.RaisePropertyChanged(nameof(SelectedItem));
                    }
                    else if (_selectedItem is not null)
                    {
                        _selectedItem = null;
                        this.RaisePropertyChanged(nameof(SelectedItem));
                    }
                }
            }
            finally
            {
                _suppressSelectionConfirm = false;
            }
        }

        /// <summary>
        /// 新建档案：打开页内新建区（填写名称/描述/测试模块后确认）
        /// </summary>
        private void CreateNewProfile()
        {
            if (IsDirty && !ConfirmDiscardChanges())
            {
                return;
            }

            // 用户已同意丢弃上一个档案的未保存修改：先清脏再展开新建区
            IsDirty = false;

            NewProfileName = GetUniqueName(LanguageManager.Instance["ARC_DefaultNewName"]);
            NewProfileDescription = string.Empty;
            NewProfileModuleId = ModuleOptions.FirstOrDefault()?.TypeId ?? string.Empty;
            IsCreating = true;
        }

        /// <summary>
        /// 确认新建：校验名称与所选模块 → Create 出档案（不落盘）→ 进入编辑态。
        /// 保持既有「进编辑态不落盘、点保存才写入」不变式。
        /// </summary>
        private void ConfirmCreate()
        {
            string name = NewProfileName.Trim();
            if (name.Length == 0)
            {
                _notification.Error(LanguageManager.Instance["ARC_NameEmptyError"]);
                return;
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_NameInvalidError"], name));
                return;
            }
            if (_profileManager.Exists(name))
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_NameDuplicateError"], name));
                return;
            }

            string moduleId = NewProfileModuleId;
            if (string.IsNullOrEmpty(moduleId))
            {
                _notification.Error(LanguageManager.Instance["ARC_NewProfileModuleRequired"]);
                return;
            }

            try
            {
                TestProfile profile = _profileManager.Create(moduleId, name);
                profile.Description = NewProfileDescription;
                ITestModuleDescriptor? descriptor = _moduleRegistry?.Get(moduleId);
                profile.DataGraph = descriptor?.CreateDefaultGraph() ?? new ProcessingGraphDefinition();

                IsCreating = false;
                _selectedItem = null;
                this.RaisePropertyChanged(nameof(SelectedItem));
                LoadForEdit(profile, string.Empty);
                IsEditing = true;
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_OperationFailed"], ex.Message));
                AppLogger.Error($"新建档案失败：{ex.Message}", ex, "Archive", category: LogCategory.Data);
            }
        }

        /// <summary>取消新建：返回管理区（不落盘）</summary>
        private void CancelCreate()
        {
            IsCreating = false;
        }

        /// <summary>
        /// 复制选中档案（支持多条）：逐条深拷贝 + 副本名查重，直接落盘不进编辑区；完成后刷新列表。
        /// 无多选时回退当前单选；单条失败不中断其余，汇总提示。
        /// </summary>
        private void DuplicateSelectedProfile()
        {
            List<ArchiveListItemViewModel> targets = ResolveActionTargets();
            if (targets.Count == 0)
            {
                _notification.Warning(LanguageManager.Instance["ARC_NoneSelected"]);
                return;
            }

            if (IsDirty && !ConfirmDiscardChanges())
            {
                return;
            }

            // 同上：复制不落盘也不重载编辑区，确认丢弃后必须就地清脏
            IsDirty = false;

            int copied = 0;
            List<string> failures = [];
            foreach (ArchiveListItemViewModel item in targets)
            {
                try
                {
                    TestProfile? source = _profileManager.GetProfile(item.Name);
                    if (source is null)
                    {
                        continue;
                    }

                    TestProfile clone = DeepClone(source);
                    clone.ProfileName = GetUniqueName(source.ProfileName + LanguageManager.Instance["ARC_CopySuffix"]);
                    clone.Description = source.Description;
                    _profileManager.SaveProfile(clone);
                    copied++;
                }
                catch (Exception ex)
                {
                    failures.Add(item.Name);
                    AppLogger.Error($"复制档案失败：{item.Name} {ex.Message}", ex, "Archive", category: LogCategory.Data);
                }
            }

            ReloadProfiles();

            if (copied > 0)
            {
                _notification.Success(string.Format(LanguageManager.Instance["ARC_DuplicateSuccessMulti"], copied));
            }
            if (failures.Count > 0)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_OperationFailed"], string.Join(", ", failures)));
            }
        }

        /// <summary>
        /// 工具栏编辑按钮入口：多选先提示只能单档案编辑，再进入当前单选档案的编辑区
        /// </summary>
        private void EnterEditSelected()
        {
            if (_selectedProfiles.Count > 1)
            {
                _notification.Warning(LanguageManager.Instance["ARC_EditSingleOnly"]);
                return;
            }

            EditProfile(_selectedItem);
        }

        /// <summary>
        /// 进入指定档案的编辑区（重新装载副本为干净状态后切换）。
        /// 以传入项为编辑对象而非当前选中态：双击行的动作对象由视图从事件源取，
        /// 不受“选中回写是否已发生”的时序影响。
        /// </summary>
        public void EditProfile(ArchiveListItemViewModel? item)
        {
            if (item is null)
            {
                return;
            }

            TestProfile? profile = _profileManager.GetProfile(item.Name);
            if (profile is not null)
            {
                LoadForEdit(DeepClone(profile), profile.ProfileName);
            }

            IsEditing = true;
        }

        /// <summary>
        /// 返回档案管理区：有未保存修改先确认放弃，取消则留在编辑区。
        /// 确认放弃即视为丢弃，必须就地清脏：编辑区此时已不可见但副本与脏标记仍在，
        /// 若不清，管理区每次切换选中（含重新点回同一档案——此时 SelectedItem 同实例早退不重载）
        /// 都会被陈脏误触二次“放弃修改”确认。
        /// </summary>
        private void BackToManagement()
        {
            if (IsDirty && !ConfirmDiscardChanges())
            {
                return;
            }

            IsDirty = false;
            IsEditing = false;
        }

        /// <summary>
        /// 删除选中档案（支持多条）：一次确认列出条数；逐条删除（被工位绑定等受保护项沿用管理器返回 false/异常），
        /// 删除正在编辑的档案时清空编辑区；完成后刷新列表并汇总提示。
        /// </summary>
        private void DeleteSelectedProfiles()
        {
            List<ArchiveListItemViewModel> targets = ResolveActionTargets();
            if (targets.Count == 0)
            {
                _notification.Warning(LanguageManager.Instance["ARC_NoneSelected"]);
                return;
            }

            // G2-8：含/不含「正在编辑」提示为两种完整句式，各用一个单键，不再双键拼接
            bool includesCurrent = targets.Any(t => !string.IsNullOrEmpty(_loadedProfileName) && t.Name == _loadedProfileName);
            string message = string.Format(
                LanguageManager.Instance[includesCurrent ? "ARC_DeleteSelectedConfirmAndCurrent" : "ARC_DeleteSelectedConfirm"],
                targets.Count);

            MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                message,
                LanguageManager.Instance["ARC_DeleteProfile"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes)
            {
                return;
            }

            int deleted = 0;
            List<string> failures = [];
            foreach (ArchiveListItemViewModel item in targets)
            {
                try
                {
                    if (_profileManager.DeleteProfile(item.Name))
                    {
                        // 删除的是正在编辑的档案：清空编辑区
                        if (item.Name == _loadedProfileName)
                        {
                            _selectedItem = null;
                            this.RaisePropertyChanged(nameof(SelectedItem));
                            LoadForEdit(new TestProfile(), string.Empty);
                        }

                        deleted++;
                    }
                    else
                    {
                        failures.Add(item.Name);
                    }
                }
                catch (Exception ex)
                {
                    failures.Add(item.Name);
                    AppLogger.Error($"删除档案失败：{item.Name} {ex.Message}", ex, "Archive", category: LogCategory.Data);
                }
            }

            ReloadProfiles();

            if (deleted > 0)
            {
                _notification.Success(string.Format(LanguageManager.Instance["ARC_DeleteSuccessMulti"], deleted));
            }
            if (failures.Count > 0)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_OperationFailed"], string.Join(", ", failures)));
            }
        }

        /// <summary>
        /// 导入档案（支持多选文件；每文件可含单个或多个档案）。
        /// 遇同名档案逐个弹框确认：是→覆盖同名，否→加序号重命名导入。
        /// </summary>
        private void ImportProfile()
        {
            Microsoft.Win32.OpenFileDialog dialog = new()
            {
                Filter = "JSON (*.json)|*.json|All files (*.*)|*.*",
                Title = LanguageManager.Instance["ARC_ImportProfile"],
                Multiselect = true
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                int importedCount = 0;
                foreach (string file in dialog.FileNames)
                {
                    IReadOnlyList<TestProfile> profiles = _profileManager.ReadProfilesFromFile(file);
                    foreach (TestProfile profile in profiles)
                    {
                        string finalName = profile.ProfileName;
                        if (_profileManager.Exists(finalName) && !ConfirmOverwrite(finalName))
                        {
                            finalName = GetUniqueName(finalName);
                        }

                        profile.ProfileName = finalName;
                        _profileManager.SaveProfile(profile);
                        importedCount++;
                    }
                }

                ReloadProfiles();
                _notification.Success(string.Format(LanguageManager.Instance["ARC_ImportSuccessMulti"], importedCount));
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_OperationFailed"], ex.Message));
                AppLogger.Error($"导入档案失败：{ex.Message}", ex, "Archive", category: LogCategory.Data);
            }
        }

        /// <summary>
        /// 导出选中档案到单个打包 JSON（单条与多条同一逻辑，数组格式）。
        /// 未多选时回退为当前单选档案；默认名「导出档案_时间戳.json」。
        /// </summary>
        private void ExportSelectedProfile()
        {
            List<string> names = _selectedProfiles.Count > 0
                ? [.. _selectedProfiles.Select(p => p.Name).Distinct()]
                : _selectedItem is not null ? [_selectedItem.Name] : [];
            if (names.Count == 0)
            {
                return;
            }

            Microsoft.Win32.SaveFileDialog dialog = new()
            {
                Filter = "JSON (*.json)|*.json",
                FileName = $"{LanguageManager.Instance["ARC_BundleDefaultName"]}_{DateTime.Now:yyyyMMddHHmmssfff}.json",
                Title = LanguageManager.Instance["ARC_ExportProfile"]
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                _profileManager.ExportProfilesToFile(names, dialog.FileName);
                _notification.Success(string.Format(LanguageManager.Instance["ARC_ExportSuccessMulti"], names.Count));
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_OperationFailed"], ex.Message));
                AppLogger.Error($"导出档案失败：{ex.Message}", ex, "Archive", category: LogCategory.Data);
            }
        }

        #endregion

        #region 保存

        /// <summary>
        /// 保存编辑中的档案副本（名称校验 → 整体落盘 → 从缓存重载编辑态）
        /// </summary>
        private void SaveEditingProfile()
        {
            string name = ProfileName.Trim();
            // 改名前的原名：重命名成功后需删除旧名档案，否则旧文件残留会被当作“复制新增”（冒烟发现的缺陷）
            string previousName = _loadedProfileName;

            // 名称校验：非空 / 非法字符 / 不与其他档案重名
            if (name.Length == 0)
            {
                _notification.Error(LanguageManager.Instance["ARC_NameEmptyError"]);
                return;
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_NameInvalidError"], name));
                return;
            }
            if (name != _loadedProfileName && _profileManager.Exists(name))
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_NameDuplicateError"], name));
                return;
            }

            try
            {
                // 模块自管目录（如固定格式上传路径）在落盘前准备，手动输入的不存在路径在此创建
                _sectionEditor?.OnBeforeSave();
                // 副本字段整体写回（保存前最后一次同步转发属性）
                WriteBackEditingProfile(name);
                _profileManager.SaveProfile(_editingProfile);

                // 重命名：新名档案已写盘，删除旧名档案，避免原名文件残留成“复制体”（新建时 previousName 为空、未改名时两名相等，均不触发）
                if (!string.IsNullOrWhiteSpace(previousName)
                    && !string.Equals(previousName, name, StringComparison.Ordinal)
                    && _profileManager.Exists(previousName))
                {
                    _profileManager.DeleteProfile(previousName);
                }

                _loadedProfileName = name;
                // 保存成功即无未保存修改：先清脏标记再刷新列表并选中新名；
                // 不重建编辑区（否则页签复位、各页签 ScrollViewer 回到顶部）。
                IsDirty = false;
                ReloadProfiles();
                bool suppressPrevious = _suppressSelectionConfirm;
                _suppressSelectionConfirm = true;
                try
                {
                    ArchiveListItemViewModel? item = Profiles.FirstOrDefault(p => p.Name == name);
                    if (item is not null)
                    {
                        _selectedItem = item;
                        this.RaisePropertyChanged(nameof(SelectedItem));
                    }
                }
                finally
                {
                    _suppressSelectionConfirm = suppressPrevious;
                }

                // 版本号与时间戳由 SaveProfile 就地自增/刷新，编辑区顶部需同步通知
                this.RaisePropertyChanged(nameof(Version));
                this.RaisePropertyChanged(nameof(VersionText));
                this.RaisePropertyChanged(nameof(ModifiedAt));
                this.RaisePropertyChanged(nameof(ModifiedAtText));

                _notification.Success(string.Format(LanguageManager.Instance["ARC_SaveSuccess"], name));
                ButtonState = SaveButtonState.Success;
            }
            catch (ArgumentException ex)
            {
                // ProfileManager 名称校验兑底
                _notification.Error(ex.Message);
                ButtonState = SaveButtonState.Failed;
            }
            catch (Exception ex)
            {
                // 落盘失败（磁盘满/文件占用/无权限等）→ 右下角粘滞卡片（非阻塞、不自动关闭），保留内联失败态
                AppLogger.Error($"保存档案失败：{ex.Message}", ex, "Archive", category: LogCategory.Data);
                FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
                _notification.RaiseCard(
                    key: $"SAVE|ARCHIVE|{name}",
                    level: AppMessageLevel.Error,
                    title: LanguageManager.Instance["ALM_Card_FileSaveFailed_Title"],
                    message: LanguageManager.Instance["ALM_Card_ArchiveSaveFailed"]
                        + FileSaveExceptionClassifier.LocalizedMessage(kind),
                    ack: true,
                    sticky: true);
                ButtonState = SaveButtonState.Failed;
            }
        }

        /// <summary>
        /// 预览页「保存」：把当前编辑副本直接落盘，但<b>不</b>重载编辑态。
        /// 与 <see cref="SaveEditingProfile"/> 的唯一差异就在最后一步：普通保存会 <c>LoadForEdit</c> 重建
        /// <see cref="GraphEditor"/>，而预览窗一直持有同一个编辑器实例，重载后它就会继续改已经脱离的那份副本，
        /// 表象是「预览页改的东西再存一次也没落盘」。
        /// </summary>
        /// <returns>true = 已落盘（含无需再存）；false = 名称校验或写盘失败，调用方应阻止关窗。</returns>
        internal bool PersistFromPreview()
        {
            string name = ProfileName.Trim();
            string previousName = _loadedProfileName;

            // 名称校验与普通保存同口径（改名校验、非法字符、重名）
            if (name.Length == 0)
            {
                _notification.Error(LanguageManager.Instance["ARC_NameEmptyError"]);
                return false;
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_NameInvalidError"], name));
                return false;
            }
            if (name != _loadedProfileName && _profileManager.Exists(name))
            {
                _notification.Error(string.Format(LanguageManager.Instance["ARC_NameDuplicateError"], name));
                return false;
            }

            try
            {
                _sectionEditor?.OnBeforeSave();
                WriteBackEditingProfile(name);
                _profileManager.SaveProfile(_editingProfile);

                // 改名：新名已写盘后删旧名档案（与普通保存同口径）
                if (!string.IsNullOrWhiteSpace(previousName)
                    && !string.Equals(previousName, name, StringComparison.Ordinal)
                    && _profileManager.Exists(previousName))
                {
                    _profileManager.DeleteProfile(previousName);
                }

                _loadedProfileName = name;

                // 先清脏标记再重载列表：列表清空时控件回写 SelectedItem=null 会误触「放弃修改」确认
                IsDirty = false;
                ReloadProfiles();

                // 重选也抑制「切换档案」语义：预览窗还持有当前编辑器，这里如果进到
                // LoadForEdit 就会重建 GraphEditor，预览页之后改的就是已脱离的旧副本。
                bool suppressPrevious = _suppressSelectionConfirm;
                _suppressSelectionConfirm = true;
                try
                {
                    ArchiveListItemViewModel? item = Profiles.FirstOrDefault(p => p.Name == name);
                    if (item is not null)
                    {
                        _selectedItem = item;
                        this.RaisePropertyChanged(nameof(SelectedItem));
                    }
                }
                finally
                {
                    _suppressSelectionConfirm = suppressPrevious;
                }

                // 版本号与时间戳由 SaveProfile 就地自增/刷新，编辑区顶部要同步
                this.RaisePropertyChanged(nameof(Version));
                this.RaisePropertyChanged(nameof(VersionText));
                this.RaisePropertyChanged(nameof(ModifiedAt));
                this.RaisePropertyChanged(nameof(ModifiedAtText));

                _notification.Success(string.Format(LanguageManager.Instance["ARC_SaveSuccess"], name));
                return true;
            }
            catch (ArgumentException ex)
            {
                // ProfileManager 名称校验兑底
                _notification.Error(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                // 落盘失败（磁盘满/文件占用/无权限等）：与编辑页保存同一张粘滞卡片
                AppLogger.Error($"保存档案失败（预览页）：{ex.Message}", ex, "Archive", category: LogCategory.Data);
                FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
                _notification.RaiseCard(
                    key: $"SAVE|ARCHIVE|{name}",
                    level: AppMessageLevel.Error,
                    title: LanguageManager.Instance["ALM_Card_FileSaveFailed_Title"],
                    message: LanguageManager.Instance["ALM_Card_ArchiveSaveFailed"]
                        + FileSaveExceptionClassifier.LocalizedMessage(kind),
                    ack: true,
                    sticky: true);
                return false;
            }
        }

        /// <summary>
        /// 重置：放弃当前未保存修改，把编辑区回退为所选档案的已保存值（LoadForEdit 抑制脏标记）
        /// </summary>
        private void ResetEditingProfile()
        {
            if (_selectedItem is null)
            {
                return;
            }

            TestProfile? profile = _profileManager.GetProfile(_selectedItem.Name);
            if (profile is not null)
            {
                LoadForEdit(DeepClone(profile), profile.ProfileName);
            }
        }

        /// <summary>
        /// 转发属性整体写回编辑副本（保存与持续同步共用）
        /// </summary>
        private void WriteBackEditingProfile(string profileName)
        {
            _editingProfile.ProfileName = profileName;
            _editingProfile.Description = Description;

            // 保存浮点精度：位数在写回时收敛到允许区间，避免手改 JSON / 控件异常值带出无意义位数
            _editingProfile.SavedValueRoundingEnable = SavedValueRoundingEnable;
            _editingProfile.SavedValueDecimalPlaces = Math.Clamp(
                SavedValueDecimalPlaces, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);

            // 序列号规则（全模块通用）
            _editingProfile.CodeRule = SerialNumberRule?.Trim() ?? string.Empty;
            _editingProfile.CodeRuleRegularExpressionEnable = SerialNumberRuleRegexEnable;

            // 模块私有档案段由 _sectionEditor 直接读写其载入的段实例（已在 CreateSectionEditor 挂到 ModuleSection），
            // 宿主不再逐字段写回测试参数与采集设置（依赖倒置：采集设置已下移至各模块档案段）。
        }

        #endregion

        #region 私有辅助

        /// <summary>
        /// 装载档案副本进编辑态（批量转发属性，抑制脏标记）
        /// </summary>
        private void LoadForEdit(TestProfile profile, string loadedProfileName)
        {
            _suppressDirty = true;
            try
            {
                EditingProfile = profile;
                _loadedProfileName = loadedProfileName;

                // 数据链图编辑器随副本重建（直接操作副本内 DataGraph 对象；
                // 数据源候选按档案归属模块的声明清单动态生成，老档案测试类型映射表同源）
                GraphEditor = new GraphEditorViewModel(
                    profile.DataGraph, _toolRegistry, NotifyPipelineModified,
                    ResolveModule(profile)?.DataSources, profile.ProfileName,
                    ResolveModule(profile)?.LegacyImportMapping)
                {
                    ImportLegacyTestParameters = ImportLegacyTestParameters
                };

                // 基本信息
                ProfileName = profile.ProfileName;
                Description = profile.Description;

                // 保存浮点精度（开关 + 小数位数；旧档案缺字段时为默认 false / 5）
                SavedValueRoundingEnable = profile.SavedValueRoundingEnable;
                SavedValueDecimalPlaces = profile.SavedValueDecimalPlaces;

                // 序列号规则（旧档案缺字段时为空规则 / 通配符模式）
                SerialNumberRule = profile.CodeRule;
                SerialNumberRuleRegexEnable = profile.CodeRuleRegularExpressionEnable;

                // 模块档案段编辑器：按归属模块描述符反射创建并载入现有段（编辑器直读写段实例；
                // 采集设置等曾通用的字段现由段承载，遗留值在创建段时迁移吸收）
                (_sectionEditor as IDisposable)?.Dispose();
                _sectionEditor = CreateSectionEditor(profile);
            }
            finally
            {
                _suppressDirty = false;
                IsDirty = false;
            }

            this.RaisePropertyChanged(nameof(CreatedAtText));
            this.RaisePropertyChanged(nameof(ModifiedAtText));
            this.RaisePropertyChanged(nameof(VersionText));
            this.RaisePropertyChanged(nameof(ModuleDisplayName));
            this.RaisePropertyChanged(nameof(SectionEditor));
            this.RaisePropertyChanged(nameof(SectionEditorViewType));
            this.RaisePropertyChanged(nameof(HasModuleSectionEditor));
            this.RaisePropertyChanged(nameof(HasDataGraph));

            // 页签回第一页（基本信息恒可见）：切换档案/新建装载/重置都走本入口，
            // 不复位则可能停在按模块能力隐藏的页签上（内容区空白）
            this.RaiseAndSetIfChanged(ref _selectedTabIndex, 0);
        }

        /// <summary>
        /// 属性写回编辑副本并标记脏状态（装载期抑制）
        /// </summary>
        private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            T old = field;
            this.RaiseAndSetIfChanged(ref field, value, propertyName!);
            if (!EqualityComparer<T>.Default.Equals(old, value))
            {
                MarkDirty();
            }
        }

        /// <summary>
        /// 持续同步：编辑属性变化即写回副本（数据链编辑器直接操作副本 Pipeline，
        /// 基本字段也保持副本实时一致，保存时仅需补名称）。
        /// 装载期（_suppressDirty）直接返回不写回：LoadForEdit 正逐字段装载副本，
        /// 此时写回会用尚未装载的 VM 旧值反向覆盖副本字段。
        /// </summary>
        private void MarkDirty()
        {
            if (_suppressDirty)
            {
                return;
            }

            // 转发字段实时写回副本，保证 EditingProfile 始终反映编辑态
            WriteBackEditingProfile(_editingProfile.ProfileName);
            IsDirty = true;
        }

        /// <summary>
        /// 数据链编辑修改通知（直接操作副本 Pipeline 对象，无需字段写回）。
        /// </summary>
        internal void NotifyPipelineModified()
        {
            if (_suppressDirty)
            {
                return;
            }
            IsDirty = true;
        }

        /// <summary>未保存修改切换确认</summary>
        private bool ConfirmDiscardChanges()
        {
            MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                LanguageManager.Instance["ARC_SwitchConfirm"],
                LanguageManager.Instance["ARC_PageTitle"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            return result == MessageBoxResult.Yes;
        }

        /// <summary>导入重名时的覆盖确认：是→覆盖同名档案，否→重命名导入</summary>
        private static bool ConfirmOverwrite(string name)
        {
            MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                string.Format(LanguageManager.Instance["ARC_OverwriteConfirm"], name),
                LanguageManager.Instance["ARC_OverwriteTitle"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            return result == MessageBoxResult.Yes;
        }

        /// <summary>
        /// 解析批量操作目标：优先多选集合，无多选时回退当前单选；均无则空列表。
        /// </summary>
        private List<ArchiveListItemViewModel> ResolveActionTargets()
        {
            if (_selectedProfiles.Count > 0)
            {
                return [.. _selectedProfiles.Distinct()];
            }

            return _selectedItem is not null ? [_selectedItem] : [];
        }

        /// <summary>JSON 往返深拷贝（与档案持久化序列化配置一致，走 <see cref="ProfileJson"/> 的 System.Text.Json）</summary>
        private static TestProfile DeepClone(TestProfile profile) => ProfileJson.Clone(profile);

        /// <summary>按档案 ModuleId 解析列表列显示名（空→未分类；未注册→原样回显 ModuleId）</summary>
        private string ResolveModuleText(string moduleId)
        {
            if (string.IsNullOrEmpty(moduleId))
            {
                return LanguageManager.Instance["ARC_ModuleUncategorized"];
            }

            ITestModuleDescriptor? module = _moduleRegistry?.Get(moduleId);
            return module is not null ? LanguageManager.Instance[module.DisplayNameKey] : moduleId;
        }

        /// <summary>名称查重（占用时追加序号后缀）</summary>
        private string GetUniqueName(string baseName)
        {
            string name = baseName;
            int suffix = 2;
            while (_profileManager.Exists(name))
            {
                name = $"{baseName}{suffix}";
                suffix++;
            }
            return name;
        }

        #endregion
    }
}
