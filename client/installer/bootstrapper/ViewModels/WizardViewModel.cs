using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using AppFramework.Installer.Engine;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Mvvm;

namespace AppFramework.Installer.ViewModels;

/// <summary>组件勾选条目（绑定组件页 CheckBox）。</summary>
public sealed class ComponentItem : ObservableObject
{
    private bool _isChecked;
    public required string Id { get; init; }
    public required string Label { get; init; }
    /// <summary>必选（fixed）：锁定勾选、置灰。</summary>
    public bool Locked { get; init; }
    /// <summary>复选框可用（必选项置灰，禁止取消）。</summary>
    public bool IsCheckEnabled => !Locked;
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (Locked) { OnPropertyChanged(); return; } // 必选不可取消
            Set(ref _isChecked, value);
        }
    }
}

/// <summary>
/// 测试家族单选条目（组件页「测试类型（生成软件分支）」区）：
/// 选中后写 {app}\VersionBranch.json，决定应用装配期加载哪些测试模块与硬件插件。
/// </summary>
public sealed class FamilyItem : ObservableObject
{
    private bool _isSelected;
    /// <summary>清单中的家族定义（Id/Label/模块/硬件/推荐组件）。</summary>
    public required FamilyDef Source { get; init; }
    public string Id => Source.Id;
    public string Label => Source.Label;
    /// <summary>清单标记的默认家族（无标记时取首个）。</summary>
    public bool IsDefault => Source.IsDefault;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}

/// <summary>向导步骤标识（决定主窗口显示哪块面板）。</summary>
public enum WizardStage { Welcome, Directory, Components, Progress, Complete, Failed, UninstallConfirm, RepairConfirm, Notice }

/// <summary>
/// 安装/修复/卸载向导视图模型。驱动 Welcome→Directory→Components→Progress→Complete，
/// 修复/卸载按模式短路到确认/进度。全程后台执行、UI 线程经 IProgress 反馈不卡死。
/// </summary>
public sealed class WizardViewModel : ObservableObject
{
    private readonly SetupRunner _runner;
    private CancellationTokenSource _cts = new();

    private WizardStage _stage = WizardStage.Welcome;
    private string _installDirectory = string.Empty;
    private string _historyDatabaseDir = string.Empty;
    private string _saveDataDir = string.Empty;
    private double _progressValue;
    private string _statusText = string.Empty;
    private string _summaryText = string.Empty;
    private bool _isRunning;
    private bool _repairMode;
    private bool _uninstallMode;
    private bool _createDesktopShortcut = true;
    private bool _createDataDirectoryShortcut = true;
    private bool _keepUserData = true;
    /// <summary>用户是否在目录页手工改过安装目录（改过后切换测试家族不再自动改回分支默认目录）。</summary>
    private bool _installDirectoryUserEdited;

    /// <summary>标题里的产品名（中文，不含 AppFramework 前缀）：选中家族切换时重算并通知。</summary>
    private string _titleProductName = ProductNames.Default;

    // —— 进度平滑动画：把引擎离散、耗时不均的步回报转成连续递增 ——
    private System.Windows.Threading.DispatcherTimer? _progressTimer;
    private double _realProgress;     // 引擎回报的真实完成度（单调不降）
    private double _displayProgress;  // 当前展示值（平滑逼近上限）
    private int _progressTotal;       // 最近回报的总步数（据此算段宽做时间爬动）
    private bool _progressFinished;   // 流程是否已真正结束（结束后才填满到 100）

    public ObservableCollection<ComponentItem> Components { get; } = new();
    /// <summary>测试家族单选列表（清单 families；旧清单为空时组件页隐藏该区，行为与改造前一致）。</summary>
    public ObservableCollection<FamilyItem> Families { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    private FamilyItem? _selectedFamily;

    /// <summary>是否存在可选测试家族（决定组件页「测试类型」区可见性）。</summary>
    public bool HasFamilies => Families.Count > 0;

    public WizardViewModel(SetupRunner runner)
    {
        _runner = runner;

        foreach (ComponentDef c in runner.Manifest.Components)
        {
            Components.Add(new ComponentItem
            {
                Id = c.Id,
                Label = c.Label,
                Locked = c.Fixed,
                IsChecked = c.Fixed || c.InFull,
            });
        }

        // 测试家族（软件分支）单选：构建 + 预选 + 联动预勾选组件。
        // 预选优先沿回上次侧载的分支（重装/升级不改现场已固化的软件分支）；
        // 无侧载（全新机器）用清单默认家族；有侧载但家族不在清单（如服务端自定义分支）则不预选——
        // 用户不点选任何家族时 BranchSelection 为 null，安装器不写侧载，现场分支保持不动。
        foreach (FamilyDef f in runner.Manifest.Families)
        {
            var item = new FamilyItem { Source = f };
            item.PropertyChanged += FamilyItemChanged;
            Families.Add(item);
        }

        // 产品身份预填（方案 §15.3）：变体由包内清单固化（本包是 full 还是 full-lic），
        // 家族取清单唯一 family 或本包清单记录的 family。同机多产品共存时先定位本产品的已装位置，
        // 避免预填到别的产品（含另一个变体）的数据目录/版本分支；本产品未装时仍会回退到
        // 「任一已装」（升级旧版/自定义分支的兼容路径，变体隔离由 SetupRunner 把关）。
        string preferredProductKey = runner.DefaultProductKey;

        // 数据位置预填：已装则读回上次侧载（沿用已设目录），未装则留空（=应用默认：历史库在 {app}\Data\Database）。
        (string? existingDb, string? existingSave) = SetupRunner.ReadExistingDataLocations(preferredProductKey);
        _historyDatabaseDir = existingDb ?? string.Empty;
        _saveDataDir = SaveDataPath.AppendDailyDataDir(existingSave) ?? string.Empty;

        // 侧载的 currentBranch 是 productKey（可能带 -lic），预选家族要剥后缀后再比对清单 families。
        string? existingProductKey = SetupRunner.ReadExistingBranchId(preferredProductKey);
        string? existingFamily = string.IsNullOrWhiteSpace(existingProductKey)
            ? null
            : BranchPaths.FamilyOf(existingProductKey);
        FamilyItem? initialFamily = Families.FirstOrDefault(f =>
                string.Equals(f.Id, existingFamily, StringComparison.OrdinalIgnoreCase))
            ?? (existingFamily is null ? Families.FirstOrDefault(f => f.IsDefault) ?? Families.FirstOrDefault() : null);
        if (initialFamily is not null)
        {
            initialFamily.IsSelected = true; // 触发 FamilyItemChanged → 记录选中 + 预勾选 + 默认安装目录联动
        }

        // 预选后按最终 productKey 落默认安装目录（未预选/清单无 families 时用已装 productKey 或本包默认键兜底）：
        // %ProgramFiles%\AppFramework\{productKey}，与其它产品（含另一个变体）互不覆盖。
        // 「已装家族不在清单」（如服务端自定义分支）时用 existingProductKey 定位其实际安装目录，
        // 否则用 UI 默认目录覆盖会把它升级到别的产品目录。
        // 产品隔离兜底（防覆盖安装）：裁剪包（唯一 family）时 existingProductKey 理应已被 SetupRunner 校验为本产品；
        // 万一泄漏别产品，也不用它定位目录，改用本包默认键，绝不把默认目录指向别产品的安装位置。
        bool packageSpecific = runner.Manifest.Families.Count == 1;
        bool existingIsForeign = packageSpecific
            && !string.IsNullOrWhiteSpace(existingProductKey)
            && !string.Equals(BranchPaths.Normalize(existingProductKey), BranchPaths.Normalize(preferredProductKey), StringComparison.OrdinalIgnoreCase);
        string? defaultProductKey = initialFamily is null && !string.IsNullOrWhiteSpace(existingProductKey) && !existingIsForeign
            ? existingProductKey
            : _selectedFamily is not null
                ? BranchPaths.WithVariant(_selectedFamily.Id, runner.IsLicensedPackage)
                : preferredProductKey;
        SetDefaultInstallDirectory(defaultProductKey);

        // 修复/卸载模式：直接进对应确认（默认页）
        _repairMode = runner.Options.Mode == RunMode.Repair;
        _uninstallMode = runner.Options.Mode == RunMode.Uninstall;

        // 标题产品名：优先已选家族，其次按本包目标 productKey 查清单；未知分支退回通用称呼
        _titleProductName = ResolveProductName(_selectedFamily?.Id);

        // 按模式确定入口页：卸载/修复若未检测到安装记录则直接进提示页（避免空跑还谎称“完成”）。
        if ((_repairMode || _uninstallMode) && !SetupRunner.IsInstalled())
        {
            _stage = WizardStage.Notice;
            _summaryText = $"未检测到已安装的{_titleProductName}，无需" + (_uninstallMode ? "卸载" : "修复") + "。";
        }
        else if (_uninstallMode) _stage = WizardStage.UninstallConfirm;
        else if (_repairMode) _stage = WizardStage.RepairConfirm;
        else _stage = WizardStage.Welcome;

        NextCommand = new RelayCommand(Next, () => !IsRunning && !ShowNotice);
        BackCommand = new RelayCommand(Back, () => !IsRunning && Stage != WizardStage.Welcome);
        BrowseCommand = new RelayCommand(Browse, () => !IsRunning && Stage == WizardStage.Directory);
        BrowseHistoryDbCommand = new RelayCommand(BrowseHistoryDb, () => !IsRunning && Stage == WizardStage.Directory);
        BrowseSaveDataCommand = new RelayCommand(BrowseSaveData, () => !IsRunning && Stage == WizardStage.Directory);
        StartCommand = new RelayCommand(async () => await StartAsync(), () => !IsRunning);
        CancelCommand = new RelayCommand(Cancel, () => !IsRunning);
        CloseCommand = new RelayCommand(() => Application.Current.Shutdown());
        LaunchAppCommand = new RelayCommand(LaunchApp);
    }

    private void LaunchApp()
    {
        try
        {
            string exe = System.IO.Path.Combine(InstallDirectory, InstallerConstants.AppExeName);
            if (System.IO.File.Exists(exe))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
                Application.Current?.Shutdown();
            }
        }
        catch (System.Exception ex) { _runner.Logger.Warn("启动应用失败：" + ex.Message); }
    }

    // —— 绑定属性 ——
    public WizardStage Stage { get => _stage; private set { if (Set(ref _stage, value)) RaiseStageFlags(); } }
    public bool ShowWelcome => _stage == WizardStage.Welcome;
    public bool ShowDirectory => _stage == WizardStage.Directory;
    public bool ShowComponents => _stage == WizardStage.Components;
    public bool ShowProgress => _stage == WizardStage.Progress;
    public bool ShowComplete => _stage == WizardStage.Complete;
    public bool ShowFailed => _stage == WizardStage.Failed;
    public bool ShowUninstallConfirm => _stage == WizardStage.UninstallConfirm;
    public bool ShowRepairConfirm => _stage == WizardStage.RepairConfirm;
    public bool ShowNotice => _stage == WizardStage.Notice;
    private void RaiseStageFlags()
    {
        foreach (var n in new[]
                 {
                     nameof(ShowWelcome), nameof(ShowDirectory), nameof(ShowComponents),
                     nameof(ShowProgress), nameof(ShowComplete), nameof(ShowFailed), nameof(ShowUninstallConfirm),
                     nameof(ShowRepairConfirm), nameof(ShowNotice),
                 })
            OnPropertyChanged(n);
    }

    public string InstallDirectory
    {
        get => _installDirectory;
        set
        {
            // 经属性赋值即视为用户手工编辑；引擎联动默认目录时走 SetDefaultInstallDirectory
            if (Set(ref _installDirectory, value))
                _installDirectoryUserEdited = true;
        }
    }
    /// <summary>历史记录数据库目录（写进 {app}\DataLocations.json；留空=应用默认）。</summary>
    public string HistoryDatabaseDir { get => _historyDatabaseDir; set => Set(ref _historyDatabaseDir, value); }
    /// <summary>存盘文件目录（写进 {app}\DataLocations.json；留空=应用默认）。</summary>
    public string SaveDataDir { get => _saveDataDir; set => Set(ref _saveDataDir, value); }
    /// <summary>是否创建桌面快捷方式（对齐 Inno desktopicon 任务）。</summary>
    public bool CreateDesktopShortcut { get => _createDesktopShortcut; set => Set(ref _createDesktopShortcut, value); }
    /// <summary>是否创建指向存盘目录的桌面快捷方式（目录由安装器组织，见 <see cref="SaveDataPath"/>）。</summary>
    public bool CreateDataDirectoryShortcut { get => _createDataDirectoryShortcut; set => Set(ref _createDataDirectoryShortcut, value); }
    /// <summary>卸载时是否保留配置/档案/日志/数据（默认 true；系统库永不删除）。</summary>
    public bool KeepUserData { get => _keepUserData; set => Set(ref _keepUserData, value); }
    public double ProgressValue { get => _progressValue; set => Set(ref _progressValue, value); }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string SummaryText { get => _summaryText; set => Set(ref _summaryText, value); }
    public bool IsRunning { get => _isRunning; set { if (Set(ref _isRunning, value)) CommandManager.InvalidateRequerySuggested(); } }
    public bool IsRepairMode => _repairMode;
    public bool IsUninstallMode => _uninstallMode;
    public bool IsInstallMode => !_repairMode && !_uninstallMode;
    public string TitleText => $"{_titleProductName} " + (_uninstallMode ? "卸载" : _repairMode ? "修复" : "安装");
    /// <summary>当前产品名（卸载/修复确认页标题用；不含 AppFramework 前缀）。</summary>
    public string ProductName => _titleProductName;
    public string UninstallHeading => $"确认卸载 {_titleProductName}";
    public string RepairHeading => $"修复 {_titleProductName}";
    /// <summary>提示页正文（未检测到安装记录等）。</summary>
    public string NoticeText => _summaryText;
    public string VersionText => "版本 " + SetupRunner.GetVersion();

    public RelayCommand NextCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand BrowseCommand { get; }
    public RelayCommand BrowseHistoryDbCommand { get; }
    public RelayCommand BrowseSaveDataCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand CloseCommand { get; }
    public RelayCommand LaunchAppCommand { get; }

    private void Next()
    {
        if (_uninstallMode)
        {
            // 入口页已为 UninstallConfirm；确认即执行卸载
            if (Stage == WizardStage.UninstallConfirm) { Stage = WizardStage.Progress; _ = StartAsync(); }
            return;
        }
        if (_repairMode)
        {
            // 入口页已为 RepairConfirm；确认即执行修复
            if (Stage == WizardStage.RepairConfirm) { Stage = WizardStage.Progress; _ = StartAsync(); }
            return;
        }

        Stage = Stage switch
        {
            WizardStage.Welcome => WizardStage.Directory,
            WizardStage.Directory => WizardStage.Components,
            WizardStage.Components => WizardStage.Progress,
            _ => Stage,
        };
        if (Stage == WizardStage.Progress) _ = StartAsync();
    }

    private void Back()
    {
        Stage = Stage switch
        {
            WizardStage.Directory => WizardStage.Welcome,
            WizardStage.Components => WizardStage.Directory,
            _ => Stage,
        };
    }

    private void Browse()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择安装位置" };
        // 定位到当前安装目录的上级，便于在其下选其父目录
        try
        {
            string? parent = Path.GetDirectoryName(_installDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) dlg.InitialDirectory = parent;
        }
        catch { /* 解析失败不阻断，交给默认对话框位置 */ }

        if (dlg.ShowDialog() == true)
        {
            string picked = dlg.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // 对齐 Inno：浏览选的是父目录，自动拼「AppFramework\{productKey}」；所选已在该层则不重复，
            // 所选恰为 AppFramework 目录则只补产品身份层（带授权版即 full-lic）。
            string productKey = ResolveTargetProductKey();
            if (EndsWithDirectory(picked, Path.Combine(InstallerConstants.DefaultDirName, productKey)))
            {
                InstallDirectory = picked;
            }
            else if (string.Equals(Path.GetFileName(picked), InstallerConstants.DefaultDirName, StringComparison.OrdinalIgnoreCase))
            {
                InstallDirectory = Path.Combine(picked, productKey);
            }
            else
            {
                InstallDirectory = Path.Combine(picked, InstallerConstants.DefaultDirName, productKey);
            }
        }
    }

    /// <summary>当前选定的测试家族：向导选中的家族 &gt; 清单唯一 family &gt; 本包默认家族。</summary>
    private string ResolveTargetFamily()
    {
        if (_selectedFamily is not null && !string.IsNullOrWhiteSpace(_selectedFamily.Id))
            return _selectedFamily.Id;
        if (_runner.Manifest.Families.Count == 1 && !string.IsNullOrWhiteSpace(_runner.Manifest.Families[0].Id))
            return _runner.Manifest.Families[0].Id;
        return _runner.ResolveDefaultFamily();
    }

    /// <summary>
    /// 当前目标产品身份键（= 家族 + 本包变体，如 <c>full-lic</c>）：安装目录联动、浏览拼层与
    /// 侧载写入都与它一致（方案 §15.3）。
    /// </summary>
    private string ResolveTargetProductKey() =>
        BranchPaths.WithVariant(ResolveTargetFamily(), _runner.IsLicensedPackage);

    /// <summary>
    /// 标题显示的产品名：清单 families[].productName → family id 静态回退 →
    /// 未知分支退回通用称呼（标题不暴露 AppFramework，也不用「综合测试平台-自定义分支」这类内部命名）；
    /// 带授权变体追加「（授权版）」。
    /// </summary>
    private string ResolveProductName(string? familyId)
    {
        string productKey = string.IsNullOrWhiteSpace(familyId)
            ? ResolveTargetProductKey()
            : BranchPaths.WithVariant(familyId, _runner.IsLicensedPackage);
        string family = BranchPaths.FamilyOf(productKey);
        FamilyDef? def = _runner.Manifest.Families.FirstOrDefault(f =>
            string.Equals(BranchPaths.Normalize(f.Id), family, StringComparison.OrdinalIgnoreCase));
        return ProductNames.ResolveKnown(productKey, def?.ProductName) ?? ProductNames.Generic;
    }

    /// <summary>产品名变更时通知所有依赖它的文案（标题栏、卸载/修复确认页）。</summary>
    private void RaiseProductNameChanged()
    {
        OnPropertyChanged(nameof(TitleText));
        OnPropertyChanged(nameof(ProductName));
        OnPropertyChanged(nameof(UninstallHeading));
        OnPropertyChanged(nameof(RepairHeading));
    }

    /// <summary>路径是否以指定目录层级结尾（用于避免浏览时重复拼接 AppFramework\{branch}）。</summary>
    private static bool EndsWithDirectory(string path, string relative)
    {
        string normalized = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        string suffix = Path.DirectorySeparatorChar + relative.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        return normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 程序联动默认安装目录（不算用户编辑）：本产品已装则沿用其实际位置，否则 %ProgramFiles%\AppFramework\{productKey}。
    /// </summary>
    private void SetDefaultInstallDirectory(string? productKey)
    {
        string dir = SetupRunner.ResolveDefaultInstallDir(productKey);
        Set(ref _installDirectory, dir, nameof(InstallDirectory));
    }

    private void BrowseHistoryDb()
    {
        string? picked = PickFolder(_historyDatabaseDir);
        if (picked != null) HistoryDatabaseDir = picked;
    }

    private void BrowseSaveData()
    {
        string? picked = PickFolder(_saveDataDir);
        // 选定路径下固定追加老程序的总目录名「每日测试数据」（已含则不重复），向导内直接显示最终目录
        if (picked != null) SaveDataDir = SaveDataPath.AppendDailyDataDir(picked)!;
    }

    /// <summary>通用选目录（不自动拼默认子目录名）；取消返回 null。</summary>
    private static string? PickFolder(string current)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择文件夹" };
        try
        {
            string trimmed = current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? parent = Path.GetDirectoryName(trimmed);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) dlg.InitialDirectory = parent;
        }
        catch { /* 解析失败不阻断，交给默认对话框位置 */ }

        return dlg.ShowDialog() == true
            ? dlg.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : null;
    }

    private void Cancel()
    {
        _cts.Cancel();
        Application.Current.Shutdown();
    }

    private HashSet<string> SelectedComponentIds()
    {
        var set = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { "app" };
        foreach (var c in Components)
            if (c.IsChecked) set.Add(c.Id);
        return set;
    }

    private void FamilyItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FamilyItem.IsSelected)) return;
        if (sender is not FamilyItem item || !item.IsSelected) return;
        _selectedFamily = item;
        ApplyFamilyPreset(item);
        // 标题跟着选中的测试类型变（同一次安装只装一个产品）
        _titleProductName = ResolveProductName(item.Id);
        RaiseProductNameChanged();
        // 用户未手工改过目录时，默认安装目录随之切到对应产品身份层（否则保留用户的选择）
        if (!_installDirectoryUserEdited)
            SetDefaultInstallDirectory(ResolveTargetProductKey());
    }

    /// <summary>
    /// 应用家族推荐预勾选：固定项恒选，其余按 recommendedComponents 精确设置（用户仍可再手动调整）。
    /// 默认家族 full 的推荐集与「清单默认勾选（fixed + inFull）」等价，既有装机行为不变。
    /// </summary>
    private void ApplyFamilyPreset(FamilyItem family)
    {
        var recommended = new HashSet<string>(family.Source.RecommendedComponents, System.StringComparer.OrdinalIgnoreCase);
        foreach (ComponentItem c in Components)
            c.IsChecked = c.Locked || recommended.Contains(c.Id);
        _runner.Logger.Info($"测试类型：{family.Label}（{family.Id}）→ 预勾选组件：{(recommended.Count == 0 ? "无（仅必选）" : string.Join("、", recommended))}");
    }

    private async Task StartAsync()
    {
        IsRunning = true;
        StartProgressAnimation();
        _cts = new CancellationTokenSource();

        InstallContext ctx;
        try
        {
            if (_uninstallMode)
            {
                string? loc = SetupRunner.ReadInstalledLocation();
                // 卸载模式不涉及安装选项，仅透传「保留用户数据」选择。
                ctx = _runner.BuildContext(keepUserData: KeepUserData);
                if (!string.IsNullOrWhiteSpace(loc)) SetInstallDirOn(ctx, loc!);
            }
            else
            {
                // 传入向导选择的安装目录、桌面快捷方式选项与数据位置（留空传 null=沿用应用默认）；
                // 测试家族仅在安装模式写侧载（修复不重写分支配置，保持现场固化结果）。
                ctx = _runner.BuildContext(SelectedComponentIds(), InstallDirectory, CreateDesktopShortcut,
                    CreateDataDirectoryShortcut,
                    historyDatabaseDirectory: BlankToNull(HistoryDatabaseDir), saveFilePath: BlankToNull(SaveDataDir),
                    branchSelection: _repairMode ? null : _selectedFamily?.Source.ToSelection());
            }
        }
        catch (System.Exception ex)
        {
            Fail(ex);
            return;
        }

        // 先构建上下文再等待：产品身份（互斥体名）由上下文按包内变体/选择/清单解析，
        // 同机多产品共存时只等本产品的应用实例（旧版无后缀名一并探测）；
        // 卸载/修复从 {app}\Uninstall 启动时，上下文已据此确定实际安装根与 productKey。
        AppInstanceWaiter.WaitForExit(System.TimeSpan.FromSeconds(20),
            () => SafeAppend("提示：应用可能仍在运行，若文件被占用部分操作会失败。"), ctx.ProductKey);

        // 只更新「真实完成度」，展示值交给 _progressTimer 平滑逼近（见 TickProgress）。
        var progress = new Progress<InstallProgress>(p =>
        {
            _progressTotal = p.Total;
            double real = p.Total == 0 ? 0 : p.Completed * 100.0 / p.Total;
            if (real > _realProgress) _realProgress = real; // 单调不降
            StatusText = p.CurrentStep;
        });

        try
        {
            if (_uninstallMode)
                await _runner.RunUninstallAsync(ctx, progress, _cts.Token);
            else
                await _runner.RunInstallAsync(ctx, progress, _cts.Token);

            if (OptionsSaveInf(ctx)) { /* /SAVEINF 落盘 */ }
            SetupRunner.CleanupWork(ctx);
            IsRunning = false;
            FinishProgressAnimation(); // 允许动画填满到 100%（约 0.3s 后），随后自动停表
            SummaryText = _uninstallMode ? "卸载完成。" : _repairMode ? "修复完成。" : "安装完成，可启动应用。";
            Stage = WizardStage.Complete;
        }
        catch (System.OperationCanceledException)
        {
            IsRunning = false;
            Application.Current.Shutdown();
        }
        catch (System.Exception ex)
        {
            Fail(ex);
        }
    }

    private static string? BlankToNull(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // —— 进度平滑动画：把引擎的离散、耗时不均的步回报转成连续递增 ——
    private void StartProgressAnimation()
    {
        _realProgress = 0;
        _displayProgress = 0;
        _progressTotal = 0;
        _progressFinished = false;
        ProgressValue = 0;
        StopProgressTimer();
        _progressTimer = new System.Windows.Threading.DispatcherTimer { Interval = System.TimeSpan.FromMilliseconds(50) };
        _progressTimer.Tick += (_, _) => TickProgress();
        _progressTimer.Start();
    }

    private void TickProgress()
    {
        double seg = _progressTotal > 0 ? 100.0 / _progressTotal : 100.0;
        // 展示上限 = 真实完成度 + 本段剩余的一部分：慢步（子进程/驱动）期间也能持续爬动，
        // 但绝不越过下一段边界，故不会谎称某步已完成。结束后上限放开到 100 填满。
        double ceil = _progressFinished ? 100.0 : System.Math.Min(_realProgress + seg * 0.85, 100.0);
        if (_displayProgress < _realProgress) _displayProgress = _realProgress; // 落后真实值时立即追平
        _displayProgress += (ceil - _displayProgress) * 0.15;                   // 平滑逼近上限
        if (_progressFinished && 100.0 - _displayProgress < 0.2) _displayProgress = 100.0;
        ProgressValue = System.Math.Clamp(_displayProgress, 0d, 100d);

        if (_progressFinished && _displayProgress >= 100.0)
            StopProgressTimer();
    }

    private void FinishProgressAnimation() => _progressFinished = true;

    private void StopProgressTimer()
    {
        if (_progressTimer is not null)
        {
            _progressTimer.Stop();
            _progressTimer = null;
        }
    }

    private void SetInstallDirOn(InstallContext ctx, string dir)
    {
        // 卸载目标覆盖为已装位置：BuildContext 已用默认，这里仅记录（ctx 不可变 InstallDirectory，用反射不必要，改为在 BuildContext 传 /DIR）
        // 简化：卸载直接用 BuildContext 已解析的默认（=已装位置）。保留日志。
        _runner.Logger.Info($"卸载目标目录：{dir}");
    }

    private bool OptionsSaveInf(InstallContext ctx)
    {
        string? saveInf = _runner.Options.SaveInfPath;
        if (string.IsNullOrEmpty(saveInf)) return false;
        ComponentSelectionInf.Save(saveInf!, ctx.SelectedComponents, ctx.BranchSelection?.Branch);
        return true;
    }

    private void Fail(System.Exception ex)
    {
        IsRunning = false;
        StopProgressTimer();
        _runner.Logger.Error("安装/卸载失败", ex);
        SummaryText = "失败：" + ex.Message;
        Stage = WizardStage.Failed;
    }

    private void SafeAppend(string line) =>
        Application.Current.Dispatcher.Invoke(() => LogLines.Add(line));

    /// <summary>订阅日志器行事件，把每行实时反映到向导日志区（进度页）。</summary>
    public void LoggerAttach(Services.InstallerLogger logger)
    {
        logger.LineLogged += line =>
            Application.Current.Dispatcher.Invoke(() =>
            {
                LogLines.Add(line);
                if (LogLines.Count > 500) LogLines.RemoveAt(0); // 有界，防长跑无限增长
            });
    }
}
