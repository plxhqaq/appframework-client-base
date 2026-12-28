// ============================================================================
//  文件：ServoPressTouchUiGuardrailTests.cs
//  说明：伺服压机触屏重构（需求1/2/4）与步序档案化管理（需求：卡片列表 + 弹窗编辑）的源码护栏。
//        这些约束靠人工 review 守不住，必须钉在测试里：
//          · 主页只剩「报警清除 / 复位回原」两个快捷按钮，点动等手动能力不得回流；
//          · 调试页保持卡片化 + 2 列大按钮 + CanDebugOperate 权限门控；
//          · 触摸规格常量不被调小（一体机无键鼠，命中面积是硬需求）；1280x720 密排档常量同样不得调小；
//          · 参数面板与工位硬件绑定彻底解耦（参数跟压机硬件实例走）；
//          · 硬件面板走应用页签基座（TabControlSliding + 描边外框），边界不得回到无样式 TabControl；
//          · 步序页 = 卡片列表 + 弹窗编辑，显隐判据只准出自 ServoPressStepFieldRules，
//            不得回流成 XAML 里的模式常量或页内定宽左标签（要求过的「标签在左上角」）。
// ============================================================================

using System.Text.RegularExpressions;

namespace AppFramework.Client.Tests.Modules;

/// <summary>伺服压机主页面 / 调试页 / 参数面板的源码级护栏。</summary>
public sealed class ServoPressTouchUiGuardrailTests
{
    private const string UiViewsFolder = @"client\AppFramework.Module.ServoPress.UI\Views";
    private const string UiViewModelsFolder = @"client\AppFramework.Module.ServoPress.UI\ViewModels";
    private const string UiRootFolder = @"client\AppFramework.Module.ServoPress.UI";

    /// <summary>仓库根锚文件（仓库根无 .sln，用宿主导项目定位）</summary>
    private const string RootAnchorRelativePath = @"client\AppFramework\AppFramework.csproj";

    [Fact]
    public void HomeView_KeepsOnlyAlarmClearAndHomeReturnShortcuts()
    {
        string xaml = ReadUiViews("ServoPressStationView.xaml");

        MatchCollection shortcuts = Regex.Matches(xaml, @"SP_Btn_[A-Za-z]+");
        Assert.Equal(2, shortcuts.Count);
        Assert.Contains("SP_Btn_ResetAlarm", shortcuts.Select(m => m.Value));
        Assert.Contains("SP_Btn_HomeReturn", shortcuts.Select(m => m.Value));
    }

    [Fact]
    public void HomeView_HasNoManualOperationEntryPoints()
    {
        string xaml = ReadUiViews("ServoPressStationView.xaml");

        // 手动能力已全部收口到设备调试页：主页再出现这些名字即能力回流
        foreach (string marker in new[] { "JogForwardButton", "JogBackwardButton", "PreviewMouseLeftButtonDown", "PreviewMouseLeftButtonUp" })
        {
            Assert.DoesNotContain(marker, xaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HomeViewModel_DoesNotExposeManualCommands()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), UiViewModelsFolder, "ServoPressStationViewModel.cs"));

        foreach (string command in new[]
        {
            "ServoEnableCommand",
            "ToggleAutoManualCommand",
            "JogForwardStartCommand",
            "JogBackwardStartCommand",
            "ZeroPointCommand",
            "ZeroDriftCommand",
            "TriggerStepCommand",
        })
        {
            Assert.DoesNotContain(command, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DebugView_IsCardizedWithTwoColumnManualButtons()
    {
        string xaml = ReadUiViews("ServoPressDeviceDebugPanelView.xaml");

        // 实时数据 3 列卡片 + 手动按钮 2 列（照扭力调试页口径）
        Assert.Contains(@"<UniformGrid Columns=""3""", xaml, StringComparison.Ordinal);
        Assert.Contains(@"<UniformGrid Grid.Row=""2"" Columns=""2""", xaml, StringComparison.Ordinal);
        // 照扭力加权限门控：无 DeviceDebugOperate 权限时手动区整体禁用
        Assert.Contains("DataContext.CanDebugOperate", xaml, StringComparison.Ordinal);
        // 手动按钮必须走宿主大触控按钮样式（56 高 + 按压动画），再抬到 64
        Assert.Contains("DeviceManualButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("SpDebugButtonMinHeight", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void TouchStyleConstants_AreNotShrunk()
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot(), UiRootFolder, "ServoPressTouchStyles.xaml"));

        // 1280x960 触屏规格：主按钮 72 / 输入 56 / 工具与页签 56（不得回调到 720 屏旧值）
        Assert.Matches(new Regex(@"x:Key=""SpTouchButtonMinHeight"">\s*72\s*<"), xaml);
        Assert.Matches(new Regex(@"x:Key=""SpTouchInputMinHeight"">\s*56\s*<"), xaml);
        Assert.Matches(new Regex(@"x:Key=""SpDebugButtonMinHeight"">\s*72\s*<"), xaml);
        Assert.Matches(new Regex(@"x:Key=""SpSettingInputMinHeight"">\s*56\s*<"), xaml);
        Assert.Matches(new Regex(@"x:Key=""SpTouchToolButtonMinHeight"">\s*56\s*<"), xaml);
        Assert.Matches(new Regex(@"x:Key=""SpTabHeaderMinHeight"">\s*56\s*<"), xaml);
    }

    [Fact]
    public void HardwareParametersPanel_IsDecoupledFromStationBindingTemplate()
    {
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");

        // 需求4：参数跟压机硬件实例走，面板不再渲染工位硬件绑定行
        Assert.DoesNotContain("StationHardwareBindingTemplate", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("{Binding Hardware}", xaml, StringComparison.Ordinal);
        // 屏幅 1280x720：硬件页 50+ 字段走「参数档」48 高输入（作业档 56 会把页内容撑出屏）
        Assert.Contains("SpSettingInputMinHeight", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void HardwareParametersPanel_UsesApplicationTabBaseWithVisibleBorder()
    {
        // 需求3：页签区「分界不足、边界模糊」的根因是裸 TabControl；必须走应用页签基座
        //（墨条 + 页签栏下 1px 分割线），并被包进一张带描边的卡里
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Contains("Style=\"{StaticResource TabControlSliding}\"", xaml, StringComparison.Ordinal);
        // TabControlSliding 自带 ItemContainerStyle，隐式 TabItem 样式不生效 —— 抬高页签头必须显式传入
        Assert.Contains("ItemContainerStyle=\"{StaticResource SpTabItemStyle}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("BorderThickness=\"0,1,0,0\"", xaml, StringComparison.Ordinal);
        // 【红线】页签头样式不得设继承型文本属性（会沿逻辑树渗进整页内容）
        Regex tabItemStyle = new(@"x:Key=""SpTabItemStyle""[\s\S]*?</Style>");
        Match headerStyle = Regex.Match(xaml, tabItemStyle.ToString());
        Assert.True(headerStyle.Success, "未找到 SpTabItemStyle（页签头样式）");
        foreach (string inherited in new[] { "FontSize", "FontWeight", "Foreground", "FontFamily" })
        {
            Assert.DoesNotContain($"Property=\"{inherited}\"", headerStyle.Value, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HardwareParametersPanel_UsesTopLabelPlacementAndNoFixedLabelColumn()
    {
        // 需求3：硬件页标签也要落在输入框左上角；定宽左标签列（LabelWidth=210）会把 1280 屏的输入区挤窄
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Matches(new Regex(@"Property=""LabelPlacement""\s+Value=""Top"""), xaml);
        Assert.DoesNotContain("LabelWidth=", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CompensationAndCalibrationTables_AreTouchTablesInOrder()
    {
        // 位置补偿 10 组 / 校正 20 点：行顺序即寄存器顺序，不得排序；每格输入 56 高触屏框
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Contains("ItemsSource=\"{Binding CompensationRows}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding CalibrationRows}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ThresholdText", xaml, StringComparison.Ordinal);
        Assert.Contains("PositionValueText", xaml, StringComparison.Ordinal);
        Assert.Contains("SetPressureText", xaml, StringComparison.Ordinal);
        Assert.Contains("ActualPressureText", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<DataGrid", xaml, StringComparison.Ordinal); // 触屏不用 DataGrid 排序/双击
    }

    [Fact]
    public void ModuleDescriptor_ContributesHardwareParametersPanel_NotStationPanel()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), UiRootFolder, "ServoPressModuleDescriptor.cs"));

        Assert.Contains("CreateHardwareParametersPanel", source, StringComparison.Ordinal);
        Assert.Contains("nameof(HardwareCategory.ServoPress)", source, StringComparison.Ordinal);
        // 旧工位段面板必须彻底摘掉，否则宿主会同时渲染两处参数入口
        Assert.DoesNotContain("StationSettingsPanel =>", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateStationSettingsPanel", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeView_DoesNotRenderPlcConnection()
    {
        // 需求1：主页移除「PLC 连接」显示，不得回流
        string xaml = ReadUiViews("ServoPressStationView.xaml");
        Assert.DoesNotContain("PlcConnectionText", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeViewModel_DoesNotExposePlcConnectionText()
    {
        // 需求1：主页 VM 不再有 PlcConnectionText 属性/通知
        string source = ReadUiViewModels("ServoPressStationViewModel.cs");
        Assert.DoesNotContain("PlcConnectionText", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsAndStepEditor_UseUnifiedComboBoxStyle()
    {
        // 需求5：下拉一律统一为应用 SettingComboBoxStyle，删除裸 HandyControl hc:ComboBox
        // 步序明细已迁到编辑弹窗，故被检文件由「列表页」换成「弹窗」；列表页仍须无 hc:ComboBox
        foreach (string file in new[] { "ServoPressStationSettingsPanelView.xaml", "ServoPressStepEditorWindow.xaml" })
        {
            string xaml = ReadUiViews(file);
            Assert.DoesNotContain("<hc:ComboBox", xaml, StringComparison.Ordinal);
            Assert.Contains("SettingComboBoxStyle", xaml, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("<hc:ComboBox", ReadUiViews("ServoPressProfileSectionEditorView.xaml"), StringComparison.Ordinal);
    }

    [Fact]
    public void StepEditors_UseTopLabelPlacement()
    {
        // 要求：标签落在输入框左上方（Top 版式），且不得再用定宽左标签列把输入区挤窄。
        // Top 版式由页/窗内的隐式 LabeledField 样式统一设定（逐字段写属性会漏），故匹配 Setter 形态
        Regex topPlacement = new(@"Property=""LabelPlacement""\s+Value=""Top""");
        foreach (string file in new[] { "ServoPressStepEditorWindow.xaml", "ServoPressProfileSectionEditorView.xaml" })
        {
            string xaml = ReadUiViews(file);
            Assert.True(topPlacement.IsMatch(xaml), $"{file} 未用隐式样式设定 LabelPlacement=Top（标签会回到左侧定宽列）");
            Assert.DoesNotContain(@"LabelWidth=""150""", xaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StepListPage_IsCardBasedArchiveFlow()
    {
        // 步序页 = 档案卡片流：明细编辑只在弹窗，页内不再留右列表单
        string list = ReadUiViews("ServoPressProfileSectionEditorView.xaml");
        Assert.Contains("<ListBox", list, StringComparison.Ordinal);
        Assert.Contains("AppListBoxStyle", list, StringComparison.Ordinal);
        Assert.Contains("ListItemTextBlockStyle", list, StringComparison.Ordinal);
        Assert.Contains("PreviewMouseLeftButtonDown", list, StringComparison.Ordinal);
        Assert.Contains("SP_Guide_StepListFlow", list, StringComparison.Ordinal);
        Assert.DoesNotContain("<DataGrid", list, StringComparison.Ordinal);
        Assert.DoesNotContain("SP_Group_StepDetail", list, StringComparison.Ordinal);
        // 1280x720：列表页工具条走「参数档」 48（七个按钮要一行排完），作业档 64 只留给底栏主操作
        Assert.Contains("SpTouchToolButtonMinHeight", list, StringComparison.Ordinal);
        Assert.DoesNotContain("SpTouchButtonMinHeight", list, StringComparison.Ordinal);

        // 双击判定在代码后台（WPF 无 MouseLeftButtonDoubleClick 事件，取 ClickCount==2）
        string listCode = ReadUiViews("ServoPressProfileSectionEditorView.xaml.cs");
        Assert.Contains("ClickCount != 2", listCode, StringComparison.Ordinal);
        Assert.Contains("ServoPressStepEditorWindow", listCode, StringComparison.Ordinal);
        Assert.Contains("EditorOpener", listCode, StringComparison.Ordinal);

        // 弹窗按依赖顺序分组，且只写绑定不写判据
        string editor = ReadUiViews("ServoPressStepEditorWindow.xaml");
        Assert.Contains("SP_Group_Basic", editor, StringComparison.Ordinal);
        Assert.Contains("SP_Group_CompleteOutput", editor, StringComparison.Ordinal);
        Assert.Contains("ModeGuideText", editor, StringComparison.Ordinal);
        // 1280x720：弹窗近全屏开（1216x656），输入走「参数档」 48，底栏主操作保留 64 高
        Assert.Contains("SpSettingInputMinHeight", editor, StringComparison.Ordinal);
        Assert.Contains("SpTouchButtonMinHeight", editor, StringComparison.Ordinal);
        Assert.Contains(@"Width=""1216"" Height=""840""", editor, StringComparison.Ordinal);
        // 步序编辑必须提供压机/软件范围一致性提示与双向同步按钮
        Assert.Contains("JudgeSyncHint", editor, StringComparison.Ordinal);
        Assert.Contains("SyncStepToGraphCommand", editor, StringComparison.Ordinal);
        Assert.Contains("SyncGraphToStepCommand", editor, StringComparison.Ordinal);
        // 六组分摆左右两栏（单列下排最重模式要滚两屏）
        Assert.Contains(@"<StackPanel Grid.Column=""0""", editor, StringComparison.Ordinal);
        Assert.Contains(@"<StackPanel Grid.Column=""2""", editor, StringComparison.Ordinal);
        // 触屏没有悬停，ToolTip 形态的单位提示现场读不到，必须换成可见标签
        Assert.DoesNotContain("ToolTip=\"{Binding [SP_Fld_Time", editor, StringComparison.Ordinal);

        // 新增即编辑 + 取消回滚：VM 不认识窗口类型，只经 EditorOpener 发意图
        string editorVm = ReadUiViewModels("ServoPressProfileSectionEditorViewModel.cs");
        Assert.Contains("EditorOpener", editorVm, StringComparison.Ordinal);
        Assert.Contains("EditStepCommand", editorVm, StringComparison.Ordinal);
        Assert.Contains("CanEditSelected", editorVm, StringComparison.Ordinal);
    }

    [Fact]
    public void StepEditor_VisibilityComesFromRulesNotXamlTriggers()
    {
        // 显隐判据的唯一事实源是逻辑层矩阵：行代理引用 rules，XAML 只绑 Show* 布尔
        string editorVm = ReadUiViewModels("ServoPressProfileSectionEditorViewModel.cs");
        Assert.Contains("ServoPressStepFieldRules", editorVm, StringComparison.Ordinal);

        foreach (string file in new[] { "ServoPressStepEditorWindow.xaml", "ServoPressProfileSectionEditorView.xaml" })
        {
            string xaml = ReadUiViews(file);
            Assert.DoesNotContain("StepInstructioMode ==", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("ConverterParameter=1", xaml, StringComparison.Ordinal);
            // 目标位置在弹窗与卡片两处都随模式折叠：只绑 Show* 布尔，不写模式常量
            Assert.Contains("ShowTargetPosition", xaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StepEditorResources_ExistInBothLanguages()
    {
        // 缺键会让界面直接显示 "[SP_Xxx]" 占位（LanguageManager 防呆），双语必须齐备
        string[] sources =
        [
            Path.Combine(UiViewsFolder, "ServoPressStepEditorWindow.xaml"),
            Path.Combine(UiViewsFolder, "ServoPressProfileSectionEditorView.xaml"),
            Path.Combine(UiViewModelsFolder, "ServoPressProfileSectionEditorViewModel.cs"),
            @"client\AppFramework.Module.ServoPress\Models\ServoPressStepFieldRules.cs",
        ];
        string[] resources =
        [
            @"client\AppFramework.Resources\Internationalization\Language\LanguageResource.resx",
            @"client\AppFramework.Resources\Internationalization\Language\LanguageResource.en-US.resx",
        ];

        SortedSet<string> keys = [];
        foreach (string source in sources)
        {
            foreach (Match match in Regex.Matches(ReadRepoFile(source), @"SP_[A-Za-z0-9_]+"))
            {
                keys.Add(match.Value);
            }
        }

        Assert.NotEmpty(keys);
        foreach (string resource in resources)
        {
            string text = ReadRepoFile(resource);
            foreach (string key in keys)
            {
                Assert.True(
                    text.Contains($"name=\"{key}\"", StringComparison.Ordinal),
                    $"{resource} 缺少资源键 {key}");
            }
        }
    }

    [Fact]
    public void SettingsView_HasNineTabsIncludingCompensationAndCalibration()
    {
        // 9 页签：连接采集单位/机械回原/传感器压力/限位安全/IO映射/补偿物料检测/触发/全闭环/校正
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        int tabs = Regex.Matches(xaml, @"<TabItem\s+Header=").Count;
        Assert.Equal(9, tabs);
        Assert.Contains("补偿·物料检测", xaml, StringComparison.Ordinal);
        Assert.Contains("MaterialInspectionEnabled", xaml, StringComparison.Ordinal);
        Assert.Contains("CompensationRows", xaml, StringComparison.Ordinal);
        Assert.Contains("CalibrationRows", xaml, StringComparison.Ordinal);
        Assert.Contains("PositionCompensationEnabled", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsView_ExposesDebounceTimeoutAndWriteSafetyHints()
    {
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Contains("SignalDebounceMs", xaml, StringComparison.Ordinal);
        Assert.Contains("EnableDisableTimeoutMs", xaml, StringComparison.Ordinal);
        Assert.Contains("OfflineFailureThreshold", xaml, StringComparison.Ordinal);
        Assert.Contains("TriggerDebounceMs", xaml, StringComparison.Ordinal);
        Assert.Contains("断电重启", xaml, StringComparison.Ordinal);
        Assert.Contains("P0-05", xaml, StringComparison.Ordinal);
        Assert.Contains("G0-72", xaml, StringComparison.Ordinal);
        Assert.Contains("写入步序参数不需要断使能", xaml, StringComparison.Ordinal);

        string settingsVm = ReadRepoFile(@"client\AppFramework.Module.ServoPress\Setting\ServoPressStationSettingsPanelViewModel.cs");
        Assert.Contains("EnableDisableTimeoutMs", settingsVm, StringComparison.Ordinal);
        Assert.Contains("SignalDebounceMs", settingsVm, StringComparison.Ordinal);
        Assert.Contains("RequiresPowerCycle", settingsVm, StringComparison.Ordinal);
        Assert.Contains("断电重启", settingsVm, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeView_ShowsRealtimePressureAndError_WithPermissionFreeResetAndHomeButtons()
    {
        string xaml = ReadUiViews("ServoPressStationView.xaml");
        Assert.Contains("CurrentPressureText", xaml, StringComparison.Ordinal);
        Assert.Contains("CurrentErrorText", xaml, StringComparison.Ordinal);
        Assert.Contains("ResetAlarmCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("HomeReturnCommand", xaml, StringComparison.Ordinal);
        // 主页两个按钮不得绑定 CanDebugOperate / 权限门控（仅允许按运行状态 HomeActionsEnabled 禁用）
        Assert.DoesNotContain("CanDebugOperate", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Permission", xaml, StringComparison.Ordinal);
        Assert.Contains("HomeActionsEnabled", xaml, StringComparison.Ordinal);

        string vm = ReadUiViewModels("ServoPressStationViewModel.cs");
        Assert.Contains("HomeActionsEnabled", vm, StringComparison.Ordinal);
        Assert.Contains("ClearAlarmFromHomeAsync", vm, StringComparison.Ordinal);
        Assert.Contains("HomeReturnFromHomeAsync", vm, StringComparison.Ordinal);
        Assert.Contains("CurrentPressureText", vm, StringComparison.Ordinal);
        Assert.Contains("CurrentErrorText", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void StepEditing_StaysInProfileSettings_NotHardwareSettingsPanel()
    {
        // 用户口径：步序跟随档案切换，必须留在档案设置页，不能挪进硬件参数面板
        string settingsXaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        string profileXaml = ReadUiViews("ServoPressProfileSectionEditorView.xaml");
        string profileVm = ReadUiViewModels("ServoPressProfileSectionEditorViewModel.cs");

        Assert.Contains("步序属于档案", settingsXaml, StringComparison.Ordinal);
        foreach (string marker in new[]
        {
            "StepRows", "AddStepCommand", "EditStepCommand", "RemoveStepCommand",
            "SyncStepToGraphCommand", "SyncGraphToStepCommand", "RangeSyncBindings",
            "ServoPressStepEditorWindow", "{Binding Steps"
        })
        {
            Assert.DoesNotContain(marker, settingsXaml, StringComparison.Ordinal);
        }

        Assert.Contains("ServoPressStepEditorWindow", ReadUiViews("ServoPressProfileSectionEditorView.xaml.cs"), StringComparison.Ordinal);
        Assert.Contains("Steps", profileVm, StringComparison.Ordinal);
    }

    [Fact]
    public void ProfileEditor_HasRangeSyncSummaryAndExplicitSyncActions()
    {
        string list = ReadUiViews("ServoPressProfileSectionEditorView.xaml");
        Assert.Contains("RangeSyncSummary", list, StringComparison.Ordinal);
        Assert.Contains("RangeSyncBindingRows", list, StringComparison.Ordinal);
        Assert.Contains("AddRangeSyncBindingCommand", list, StringComparison.Ordinal);
        Assert.Contains("RemoveCommand", list, StringComparison.Ordinal);
        Assert.Contains("OutputOptions", list, StringComparison.Ordinal);
        Assert.Contains("StepOptions", list, StringComparison.Ordinal);
        Assert.Contains("SyncAllToGraphCommand", list, StringComparison.Ordinal);
        Assert.Contains("SyncAllFromGraphCommand", list, StringComparison.Ordinal);
        string vm = ReadUiViewModels("ServoPressProfileSectionEditorViewModel.cs");
        Assert.Contains("IGraphAwareProfileSectionEditor", vm, StringComparison.Ordinal);
        Assert.Contains("SyncStepToGraph", vm, StringComparison.Ordinal);
        Assert.Contains("SyncGraphToStep", vm, StringComparison.Ordinal);
        // 范围同步全部显式维护：不得自动/默认绑定或静默建立
        Assert.Contains("AddRangeSyncBinding", vm, StringComparison.Ordinal);
        Assert.Contains("RangeSyncBindingRowViewModel", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("EnsureDefaultBindings", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("EnsureDefaultRangeSyncBinding", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("默认绑定", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("自动建立", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void ModuleDescriptor_EnablesDataChainAndDefaultGraph()
    {
        string source = ReadRepoFile(Path.Combine(UiRootFolder, "ServoPressModuleDescriptor.cs"));
        Assert.Contains("ServoPressDataChainDefaults.DataSources", source, StringComparison.Ordinal);
        Assert.Contains("ServoPressDataChainDefaults.CreateDefaultGraph", source, StringComparison.Ordinal);
        Assert.Contains("ServoPressPersistenceContribution.Instance", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ServoPressBusinessViewModels_ReadWriteViaTransportNotPlcClient()
    {
        // 需求2/8：调试面板与压机功能页只依赖 IServoPressTransport，不得回流 IPlcClient
        foreach (string file in new[] { "ServoPressDeviceDebugPanelViewModel.cs", "ServoPressDeviceWindowViewModel.cs" })
        {
            string source = ReadUiViewModels(file);
            Assert.DoesNotContain("IPlcClient", source, StringComparison.Ordinal);
            Assert.Contains("IServoPressTransport", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ServoPressDeviceFunctionWindow_IsRegisteredInCompositionRoot()
    {
        // 需求8：功能页描述符登记进组合根集中清单（full 分支必存）
        string source = ReadRepoFile(@"client\AppFramework\Composition\DeviceFunctionWindows.cs");
        Assert.Contains("ServoPressDeviceWindowDescriptor.Instance", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ServoPressBindingRow_IsOptIn_OnlyShownForWhitelistedModules()
    {
        // 硬件设置：伺服压机绑定行为「按需 opt-in」，仅当模块声明非空白名单时才显示；
        // 绝不能写成 `is null or { Count: > 0 }`（否则未声明压机的所有模块都会错误地显示绑定行）。
        string source = ReadRepoFile(@"client\AppFramework\ViewModels\Setting\StationSettingItemViewModel.cs");
        Assert.Contains("ShowsServoPress = capabilities?.AllowedServoPressTypeIds is { Count: > 0 };", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowsServoPress = capabilities?.AllowedServoPressTypeIds is null or", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ServoPressModule_BindsPressOnly_NotPlc()
    {
        // 压机已为独立硬件（自带传输）：本测试类型不再绑定 PLC（AllowedPlcTypeIds 为空集），
        // 只声明信捷 HPF 专机白名单。
        string source = File.ReadAllText(Path.Combine(RepoRoot(), UiRootFolder, "ServoPressModuleDescriptor.cs"));
        Assert.DoesNotContain("ModbusRtu", source, StringComparison.Ordinal);
        Assert.Contains("AllowedServoPressTypeIds", source, StringComparison.Ordinal);
        Assert.Contains("HardwareDeviceTypes.XinjeHpfServoPress", source, StringComparison.Ordinal);
    }

    private static string ReadUiViews(string fileName) =>
        File.ReadAllText(Path.Combine(RepoRoot(), UiViewsFolder, fileName));

    private static string ReadUiViewModels(string fileName) =>
        File.ReadAllText(Path.Combine(RepoRoot(), UiViewModelsFolder, fileName));

    private static string ReadRepoFile(string repoRelativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot(), repoRelativePath));

    /// <summary>仓库根：从测试输出目录向上查找（以 client\AppFramework\AppFramework.csproj 为锚，仓库根无 .sln）。</summary>
    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, RootAnchorRelativePath)))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未找到仓库根（以 client\\AppFramework\\AppFramework.csproj 为锚）");
    }
}
