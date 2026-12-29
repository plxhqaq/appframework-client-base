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

        // 实时数据 10 格 -> 5 列 × 2 行网格：末列 2 倍宽（故障码/历史故障同处最右列），格坐标走 LayoutRow/LayoutColumn 绑定
        Assert.Contains(@"<ColumnDefinition Width=""2*""/>", xaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"Grid.Row\" Value=\"{Binding LayoutRow}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"Grid.Column\" Value=\"{Binding LayoutColumn}\"", xaml, StringComparison.Ordinal);
        // 触屏不便悬浮查看：读数值样式必须允许换行完整显示
        Assert.Contains(@"TextWrapping"" Value=""Wrap""", xaml, StringComparison.Ordinal);
        Assert.Contains(@"<UniformGrid Grid.Row=""2"" Columns=""2""", xaml, StringComparison.Ordinal);
        // 光栅脉冲格可点切换 mm/脉冲：MouseBinding 挂 TapCommand，ToolTip 走带切换提示的 ToolTipText
        Assert.Contains(@"MouseBinding MouseAction=""LeftClick"" Command=""{Binding TapCommand}""", xaml, StringComparison.Ordinal);
        Assert.Contains("ToolTip=\"{Binding ToolTipText}\"", xaml, StringComparison.Ordinal);
        // IO 监控卡片：复用框架通用 IoIndicator 大灯瓦片；输入 7 列×2 行 = SI1..SI12（带 P5 预设功能描述）
        // + FN12/FN13（U5-17 功能位：报警清除/物料检测），输出 4 列×2 行，输入输出分组各带标题
        Assert.Contains("ui:IoIndicator", xaml, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding InputLamps}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding OutputLamps}\"", xaml, StringComparison.Ordinal);
        Assert.Contains(@"<UniformGrid Columns=""7""", xaml, StringComparison.Ordinal);
        Assert.Contains(@"<UniformGrid Columns=""4""", xaml, StringComparison.Ordinal);
        // 被隐藏的三张卡片标题文字连同资源键整体删除，且调试面板不再残留隐藏占位节点
        Assert.DoesNotContain("SP_Dbg_Card", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Visibility=\"Collapsed\"", xaml, StringComparison.Ordinal);
        string appXaml = ReadRepoFile(@"client\AppFramework\App.xaml");
        Assert.Contains(@"<Style TargetType=""{x:Type ui:IoIndicator}""", appXaml, StringComparison.Ordinal);
        // 手动按钮顺序：手自动/报警清除 → 复位回原/零漂 → 正/反点动 → 光栅尺清零/伺服使能
        string[] buttonOrder =
        [
            "SP_Btn_AutoManual", "SP_Btn_ResetAlarm",
            "SP_Btn_HomeReturn", "SP_Btn_ZeroDrift",
            "SP_Btn_JogForward", "SP_Btn_JogBackward",
            "SP_Btn_ZeroPoint", "SP_Btn_ServoEnable",
        ];
        int previousIndex = -1;
        foreach (string key in buttonOrder)
        {
            int index = xaml.IndexOf(key, StringComparison.Ordinal);
            Assert.True(index > previousIndex, $"手动按钮顺序缺少或乱序：{key}");
            previousIndex = index;
        }
        // 光栅尺清零按钮带防误导 ToolTip
        Assert.Contains("SP_Dbg_ZeroPointHint", xaml, StringComparison.Ordinal);
        // 刷新指纹必须同时含硬件使能与软件使能、光栅脉冲，否则对应格文本变化不会触发刷新
        string debugVm = ReadUiViewModels("ServoPressDeviceDebugPanelViewModel.cs");
        Assert.Contains("snapshot.SoftwareEnableState,", debugVm, StringComparison.Ordinal);
        Assert.Contains("snapshot.RasterPulse,", debugVm, StringComparison.Ordinal);
        Assert.Contains("SP_Dbg_RasterPulseHint", debugVm, StringComparison.Ordinal);
        // 换位（行主序）：故障码紧随当前位置进第一行末列，实时速度退到光栅脉冲之后（第二行第四列）
        int positionIdx = debugVm.IndexOf("_itemPosition,", StringComparison.Ordinal);
        int faultIdx = debugVm.IndexOf("_itemFault,", StringComparison.Ordinal);
        int enableIdx = debugVm.IndexOf("_itemServoEnable,", StringComparison.Ordinal);
        int rasterIdx = debugVm.IndexOf("_itemRasterPulse,", StringComparison.Ordinal);
        int speedIdx = debugVm.IndexOf("_itemSpeed,", StringComparison.Ordinal);
        Assert.True(positionIdx > 0 && positionIdx < faultIdx && faultIdx < enableIdx, "故障码应紧随当前位置（第一行末列）");
        Assert.True(rasterIdx > 0 && rasterIdx < speedIdx, "实时速度应移到光栅脉冲之后（第二行第四列）");
        Assert.Contains("RealtimeItems[i].LayoutRow = i / 5;", debugVm, StringComparison.Ordinal);
        // 输入灯描述 = P5 出厂预设 12 个功能键（SI1 伺服使能 … SI12 下限位），语言切换时随 RefreshTexts 重取词
        foreach (string key in new[]
        {
            "SP_Dbg_SiEnable", "SP_Dbg_SiStart", "SP_Dbg_SiPause", "SP_Dbg_SiEStop",
            "SP_Dbg_SiResetHome", "SP_Dbg_SiAutoManual", "SP_Dbg_SiJogDown", "SP_Dbg_SiJogUp",
            "SP_Dbg_SiLightCurtain", "SP_Dbg_SiOrigin", "SP_Dbg_SiUpperLimit", "SP_Dbg_SiLowerLimit",
        })
        {
            Assert.Contains($"\"{key}\"", debugVm, StringComparison.Ordinal);
        }
        Assert.Contains("lamp.RefreshText()", debugVm, StringComparison.Ordinal);
        string resxZh = ReadRepoFile(@"client\AppFramework.Resources\Internationalization\Language\LanguageResource.resx");
        Assert.DoesNotContain("SP_Dbg_CardIo", resxZh, StringComparison.Ordinal);
        Assert.Contains("SP_Dbg_SiJogDown", resxZh, StringComparison.Ordinal);
        // U5-17 功能位两盏（报警清除 bit12 / 物料检测 bit13）：进灯组、进指纹、有中英文案
        Assert.Contains("\"SP_Dbg_FnAlarmClear\"", debugVm, StringComparison.Ordinal);
        Assert.Contains("\"SP_Dbg_FnMaterialInspection\"", debugVm, StringComparison.Ordinal);
        Assert.Contains("snapshot.FunctionInputBits,", debugVm, StringComparison.Ordinal);
        Assert.Contains("InputLamps[12].SetOn(snapshot.IsAlarmClearInput);", debugVm, StringComparison.Ordinal);
        Assert.Contains("InputLamps[13].SetOn(snapshot.IsMaterialInspectionInput);", debugVm, StringComparison.Ordinal);
        Assert.Contains("SP_Dbg_FnAlarmClear", resxZh, StringComparison.Ordinal);
        // 旧「PLC 连接格 / IO 十六进制格 / Ready 占位脉冲格」不再出现（连接走标题徽标，IO 走状态灯卡片）
        Assert.DoesNotContain("_itemConnection", debugVm, StringComparison.Ordinal);
        Assert.DoesNotContain("_itemIo", debugVm, StringComparison.Ordinal);
        Assert.Contains("SpDebugReadoutValueFontSize", xaml, StringComparison.Ordinal);
        Assert.Contains("SpDebugReadoutLabelFontSize", xaml, StringComparison.Ordinal);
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
        // 只读实时读数走紧凑档（20px 值 / 12px 标签，完整可读即可，不占触控按钮空间）
        Assert.Matches(new Regex(@"x:Key=""SpDebugReadoutValueFontSize"">\s*20\s*<"), xaml);
        Assert.Matches(new Regex(@"x:Key=""SpDebugReadoutLabelFontSize"">\s*12\s*<"), xaml);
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
    public void HardwareParametersPanel_UsesCollapsibleCardAndBorderlessTabControl()
    {
        // 需求4：6 页签整体放入可折叠卡片内部，页签自身不再画外框
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Contains("<ui:CollapsibleSettingCard", xaml, StringComparison.Ordinal);
        Assert.Contains("Style=\"{StaticResource CardStyle}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Style=\"{StaticResource TabControlSliding}\"", xaml, StringComparison.Ordinal);
        // TabControlSliding 自带 ItemContainerStyle，隐式 TabItem 样式不生效 —— 抬高页签头必须显式传入
        Assert.Contains("ItemContainerStyle=\"{StaticResource SpTabItemStyle}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("BorderThickness=\"0\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("BorderThickness=\"0,1,0,0\"", xaml, StringComparison.Ordinal);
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
    public void HardwareParametersPanel_UsesUnifiedOneRowPerSettingTemplate()
    {
        // 需求2：6 页签统一走 RegisterRowTemplate「一行一项」；文本/数值/开关/下拉由行 VM 控制
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Contains("x:Key=\"RegisterRowTemplate\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowText", xaml, StringComparison.Ordinal);
        Assert.Contains("IsEnabled=\"{Binding IsEnabled}\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("LabelWidth=", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CompensationAndCalibrationTables_AreNumericRowsInOrder()
    {
        // 位置补偿 10 组 / 校正 20 点：行顺序即寄存器顺序，不得排序；改用数值输入框避免文本校验参差
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Contains("ItemsSource=\"{Binding CompensationRows}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding CalibrationRows}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ThresholdValue", xaml, StringComparison.Ordinal);
        Assert.Contains("PositionValue", xaml, StringComparison.Ordinal);
        Assert.Contains("SetPressureValue", xaml, StringComparison.Ordinal);
        Assert.Contains("ActualPressureValue", xaml, StringComparison.Ordinal);
        Assert.Contains("<hc:NumericUpDown", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ThresholdText", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PositionValueText", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SetPressureText", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ActualPressureText", xaml, StringComparison.Ordinal);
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
        // 弹窗默认 1120x640 适配触屏工作区（不再用超屏的 1216x840），输入走「参数档」 48，底栏主操作保留 64 高
        Assert.Contains("SpSettingInputMinHeight", editor, StringComparison.Ordinal);
        Assert.Contains("SpTouchButtonMinHeight", editor, StringComparison.Ordinal);
        Assert.Contains(@"Width=""1120"" Height=""640"" MinWidth=""900"" MinHeight=""520""", editor, StringComparison.Ordinal);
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
    public void ProfileStepList_UsesUniformFullWidthAlignedRows()
    {
        // 需求1：步序列表改为等宽满行 Grid（固定列宽 + 自适应星号列），不得回退为定宽换行卡片
        string list = ReadUiViews("ServoPressProfileSectionEditorView.xaml");
        Assert.Contains("x:Key=\"StepRowStyle\"", list, StringComparison.Ordinal);
        Assert.DoesNotContain("StepCardStyle", list, StringComparison.Ordinal);
        Assert.DoesNotContain("CardCellStyle", list, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Width=""320""", list, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Width=""92""", list, StringComparison.Ordinal);
        Assert.Contains(@"<Border Style=""{StaticResource StepRowStyle}""", list, StringComparison.Ordinal);
    }

    [Fact]
    public void ProfileEditor_OrdersCollapsibleCardsAndUsesAdaptiveInputs()
    {
        string list = ReadUiViews("ServoPressProfileSectionEditorView.xaml");
        // 卡片顺序：步序列表 → 绑定范围 → 档案设置，且三张卡均为可折叠卡
        int stepsCard = list.IndexOf("SP_Section_Steps", StringComparison.Ordinal);
        int rangeCard = list.IndexOf("SP_Section_RangeBindings", StringComparison.Ordinal);
        int profileCard = list.IndexOf("SP_Group_Profile", StringComparison.Ordinal);
        Assert.True(stepsCard >= 0 && rangeCard > stepsCard && profileCard > rangeCard);
        Assert.True(Regex.Matches(list, "<ui:CollapsibleSettingCard ").Count >= 3);

        // 绑定行/档案设置输入不再写死像素宽，改由星号列占满一行
        Assert.DoesNotContain(@"Width=""190""", list, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Width=""210""", list, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Width=""130""", list, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Width=""260""", list, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Width=""330""", list, StringComparison.Ordinal);
        Assert.Contains("Grid.ColumnDefinitions", list, StringComparison.Ordinal);
        Assert.Contains("<ColumnDefinition Width=\"2*\"/>", list, StringComparison.Ordinal);
        Assert.Contains("ProfileComboStyle", list, StringComparison.Ordinal);
        Assert.Contains("ProfileNumberStyle", list, StringComparison.Ordinal);
        Assert.Contains("ProfileTextBoxStyle", list, StringComparison.Ordinal);

        // 选中态背景画在行 Border 自身上（ListBoxItem 容器不再叠加选中背景层）
        Assert.Contains("x:Key=\"StepListItemStyle\"", list, StringComparison.Ordinal);
        Assert.Contains("ItemContainerStyle=\"{StaticResource StepListItemStyle}\"", list, StringComparison.Ordinal);
        Assert.Contains("<Trigger Property=\"IsSelected\" Value=\"True\">", list, StringComparison.Ordinal);
        Assert.Contains(@"<Setter Property=""Background"" Value=""{DynamicResource PrimaryBgBrush}""/>", list, StringComparison.Ordinal);
        Assert.DoesNotContain("<Setter Property=\"BorderThickness\" Value=\"2\"/>", list, StringComparison.Ordinal);

        // 默认只展开步序列表：绑定范围与档案设置默认折叠，给步序留出可视高度
        Assert.Equal(2, Regex.Matches(list, "IsExpanded=\"False\"").Count);
        Assert.Contains("x:Name=\"StepListCard\" Grid.Row=\"0\" Style=", list, StringComparison.Ordinal);

        // 步序列表必须有可用纵向滚动条（容器受限时标准 ScrollViewer 自动出现滑块）
        Assert.Contains("x:Key=\"StepListBoxStyle\"", list, StringComparison.Ordinal);
        Assert.Contains("BasedOn=\"{StaticResource AppListBoxStyle}\"", list, StringComparison.Ordinal);
        Assert.Contains("Style=\"{StaticResource StepListBoxStyle}\"", list, StringComparison.Ordinal);
        Assert.Contains("VerticalScrollBarVisibility=\"{TemplateBinding ScrollViewer.VerticalScrollBarVisibility}\"", list, StringComparison.Ordinal);
        Assert.Contains("ScrollViewer.VerticalScrollBarVisibility=\"Auto\"", list, StringComparison.Ordinal);

        // 步序操作按钮走与档案管理顶部一致的 ElementGroup + 图标按钮，主操作/删除带颜色
        Assert.Contains("<hc:ElementGroup Grid.Row=\"1\"", list, StringComparison.Ordinal);
        Assert.Equal(7, Regex.Matches(list, "<ui:IconButtonControl IconGlyph=").Count);
        foreach (string glyph in new[] { "e65a", "e7e5", "e66e", "e6a8", "e6c2", "e6c1", "e685" })
        {
            Assert.Contains($"IconGlyph=\"&#x{glyph};\"", list, StringComparison.Ordinal);
        }
        Assert.Contains("Style=\"{StaticResource SettingPrimaryButtonStyle}\"", list, StringComparison.Ordinal);
        Assert.Contains("Style=\"{StaticResource SettingDangerButtonStyle}\"", list, StringComparison.Ordinal);
        Assert.DoesNotContain("<WrapPanel Grid.Row=\"1\"", list, StringComparison.Ordinal);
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
    public void SettingsView_HasCompactTabsIncludingCompensationAndCalibration()
    {
        // 小分辨率下页签不得超过 6 个且标题统一为四字，避免页签栏显示不全
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        MatchCollection headerMatches = Regex.Matches(xaml, @"<TabItem\s+Header=""([^""]+)""");
        Assert.Equal(6, headerMatches.Count);
        List<string> headers = [];
        foreach (Match match in headerMatches)
        {
            headers.Add(match.Groups[1].Value);
        }
        Assert.Equal("采集单位,机械安全,IO映射,触发控制,补偿检测,闭环校正", string.Join(",", headers));
        Assert.All(headers, header => Assert.True(header.Length <= 4, $"页签标题过长：{header}"));
        // 卡片标题不再暴露页签数量
        Assert.DoesNotContain("9 页签", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("9页签", xaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"伺服压机硬件参数\"", xaml, StringComparison.Ordinal);
        Assert.Contains("CompensationToggleRows", xaml, StringComparison.Ordinal);
        Assert.Contains("MaterialInspectionRows", xaml, StringComparison.Ordinal);
        Assert.Contains("CompensationRows", xaml, StringComparison.Ordinal);
        Assert.Contains("CalibrationToggleRows", xaml, StringComparison.Ordinal);
        Assert.Contains("CalibrationRows", xaml, StringComparison.Ordinal);

        string settingsVm = ReadRepoFile(@"client\AppFramework.Module.ServoPress\Setting\ServoPressStationSettingsPanelViewModel.cs");
        Assert.Contains("MaterialInspectionEnabled", settingsVm, StringComparison.Ordinal);
        Assert.Contains("PositionCompensationEnabled", settingsVm, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsView_ExposesDebounceTimeoutAndWriteSafetyHints()
    {
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.Contains("ConnectionSettingRows", xaml, StringComparison.Ordinal);
        Assert.Contains("TriggerSettingRows", xaml, StringComparison.Ordinal);
        Assert.Contains("AutoZeroSettingRows", xaml, StringComparison.Ordinal);
        Assert.Contains("断电重启", xaml, StringComparison.Ordinal);
        Assert.Contains("P0-05", xaml, StringComparison.Ordinal);
        Assert.Contains("G0-72", xaml, StringComparison.Ordinal);
        Assert.Contains("写入步序参数不需要断使能", xaml, StringComparison.Ordinal);

        string settingsVm = ReadRepoFile(@"client\AppFramework.Module.ServoPress\Setting\ServoPressStationSettingsPanelViewModel.cs");
        Assert.Contains("EnableDisableTimeoutMs", settingsVm, StringComparison.Ordinal);
        Assert.Contains("SignalDebounceMs", settingsVm, StringComparison.Ordinal);
        Assert.Contains("TriggerDebounceMs", settingsVm, StringComparison.Ordinal);
        Assert.Contains("AutoZeroDriftEnabled", settingsVm, StringComparison.Ordinal);
        Assert.Contains("AutoZeroDriftDelayMs", settingsVm, StringComparison.Ordinal);
        Assert.Contains("RequiresPowerCycle", settingsVm, StringComparison.Ordinal);
        Assert.Contains("断电重启", settingsVm, StringComparison.Ordinal);
    }

    [Fact]
    public void HardwareParametersPanel_HasNoPrimaryOrSecondaryPortFieldsInTabs()
    {
        // 需求3：主接口类型/副串口都归上方连接区，参数页签内不得重复出现
        string xaml = ReadUiViews("ServoPressStationSettingsPanelView.xaml");
        Assert.DoesNotContain("PrimaryInterface", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SecondaryPortEnabled", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SecondaryInterfaceType", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SecondaryPortName", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeView_ShowsRealtimePressureAndError_WithPermissionFreeResetAndHomeButtons()
    {
        string xaml = ReadUiViews("ServoPressStationView.xaml");
        Assert.Contains("ItemsSource=\"{Binding Figures}\"", xaml, StringComparison.Ordinal);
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
    public void HomeView_CompactsTopBarAndPlacesPressureFaultAtStatusRowRight()
    {
        string xaml = ReadUiViews("ServoPressStationView.xaml");
        // 低频的档案切换与手动码不占两行高度：顶栏只保留单行输入控件
        Assert.DoesNotContain("FontSize=\"40\"", xaml, StringComparison.Ordinal);
        Assert.Contains("TriggerModeHintStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("Grid.Column=\"3\" Width=\"186\"", xaml, StringComparison.Ordinal);
        // 关键结果精简为 5 列 x 2 行 10 项（伺服状态合并使能，故障码显示故障信息文本）
        Assert.Contains("UniformGrid Columns=\"5\"", xaml, StringComparison.Ordinal);
        // 曲线不再套卡片 Border：图表控件直接放列 0，最大化绘图空间
        Assert.Contains("<controls:ScottPlotChartControl Grid.Column=\"0\" x:Name=\"Chart\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"实时压力\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"当前故障\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Grid.Column=\"1\" Margin=\"14,0,0,0\" Padding=\"14,0,0,0\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding Figures}\"", xaml, StringComparison.Ordinal);
        // 两个快捷按钮移到序列号/总结果行，独立夹在两张卡片中间
        Assert.Contains("Grid.Column=\"1\" Margin=\"0,0,8,0\" VerticalAlignment=\"Stretch\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Grid.Column=\"2\" Margin=\"0,0,8,0\" VerticalAlignment=\"Stretch\"", xaml, StringComparison.Ordinal);

        // 主页表格样式对齐记录查询页基样式后，再套主题库 small 键（行高/列头高绑 RowHeightCompact），
        // 视图不写死行高；序号走 hc 内置 DataGridRowHeader（LoadingRow 赋号），不建 SP_Col_No 序号列；保持只读；
        // 定宽数值列改 SizeToHeader，保证中英文表头文字不被裁切
        Assert.DoesNotContain("HomeTableStyle", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SP_Col_No", xaml, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(xaml, "Style=\"\\{StaticResource AntDataGridSmallStyle\\}\"").Count);
        Assert.DoesNotContain("RowHeight=\"", xaml, StringComparison.Ordinal);
        Assert.True(Regex.Matches(xaml, "Width=\"SizeToHeader\"").Count >= 6, "步序/数据链定宽列应全部 SizeToHeader");
        string antTable = ReadRepoFile(Path.Combine("client", "AppFramework.UI", "Themes", "Controls", "AntTable.xaml"));
        Assert.Contains("x:Key=\"AntDataGridSmallStyle\"", antTable, StringComparison.Ordinal);
        Assert.Contains("RowHeightCompact", antTable, StringComparison.Ordinal);
        // small 样式字号同步降档（密集档 FontSize75），否则正文号下整行列宽放不下
        Assert.Contains("Property=\"FontSize\" Value=\"{Binding FontSize75", antTable, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(xaml, "LoadingRow=\"Table_LoadingRow\"").Count);
        Assert.Equal(2, Regex.Matches(xaml, "IsReadOnly=\"True\"").Count);
        string viewCs = ReadRepoFile(Path.Combine("client", "AppFramework.Module.ServoPress.UI", "Views", "ServoPressStationView.xaml.cs"));
        Assert.Contains("e.Row.Header = (e.Row.GetIndex() + 1).ToString()", viewCs, StringComparison.Ordinal);

        // 数据链结果卡在上、步序卡在下（物理顺序与 Grid.Row 一致）；两个区块标题用 CommentFontSize 缩小省空间
        Assert.True(
            xaml.IndexOf("SP_Section_DataChainResult", StringComparison.Ordinal) <
            xaml.IndexOf("SP_Section_Steps", StringComparison.Ordinal),
            "数据链结果卡应定义在步序卡之前");
        // 手改后卡片不再套 Border，直接用 Grid 分行（数据链 0 / 步序 1）
        Assert.True(
            xaml.IndexOf("<Grid Grid.Row=\"0\">", StringComparison.Ordinal) <
            xaml.IndexOf("<Grid Grid.Row=\"1\">", StringComparison.Ordinal),
            "数据链卡应占 Grid.Row 0，步序卡占 Grid.Row 1");
        Assert.Equal(2, Regex.Matches(xaml, "FontSize=\"\\{Binding CommentFontSize").Count);

        string vm = ReadUiViewModels("ServoPressStationViewModel.cs");
        // 普通软件触发不再显示“软件触发 · 普通（启动运行）”提示
        Assert.DoesNotContain("软件触发 · 普通（启动运行）", vm, StringComparison.Ordinal);
        // 10 项精简布局：状态合并使能、新增当前位置；电压/IO/独立使能/光栅/当前故障格删除
        Assert.Equal(10, Regex.Matches(vm, "Figures\\.Add\\(new\\(\"").Count);
        Assert.Contains("new(\"SP_Fig_RealtimePressure\")", vm, StringComparison.Ordinal);
        Assert.Contains("new(\"SP_Fig_CurrentPosition\")", vm, StringComparison.Ordinal);
        Assert.Contains("Figures[0].Value = _snapshot.HasData", vm, StringComparison.Ordinal);
        Assert.Contains("_snapshot.EnableState != 0 || _snapshot.SoftwareEnableState != 0", vm, StringComparison.Ordinal);
        Assert.Contains("Figures[2].Value = $\"{currentPressureText} {unit}\"", vm, StringComparison.Ordinal);
        Assert.Contains("Figures[3].Value = _snapshot.HasData ? $\"{_snapshot.PositionMm.ToString(positionFormat)} mm\" : \"—\";", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("new(\"SP_Fig_Voltage\")", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("new(\"SP_Fig_Io\")", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("new(\"SP_Fig_CurrentFault\")", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("new(\"SP_Fig_RasterPulse\")", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("new(\"SP_Fig_ServoEnable\")", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeErrors_ReportOnlyInAppBottomRightCard_NotCenteredDialog()
    {
        string context = ReadRepoFile(Path.Combine("client", "AppFramework.Module.ServoPress", "Runtime", "ServoPressContext.cs"));
        // 声明应用内提示：组合根（App.xaml.cs）据此跳过该运行时的居中阻塞弹窗，消除居中+右下角双弹
        Assert.Contains("public bool UsesInAppErrorNotification => true;", context, StringComparison.Ordinal);

        string vm = ReadUiViewModels("ServoPressStationViewModel.cs");
        // ErrorReported 统一收口 → 右下角粘滞错误卡（与容阻/绝缘/内阻模块同口径）
        Assert.Contains("_context.ErrorReported += OnContextErrorReported;", vm, StringComparison.Ordinal);
        Assert.Contains("_context.ErrorReported -= OnContextErrorReported;", vm, StringComparison.Ordinal);
        Assert.Contains("RT_ERROR|{_context.ModuleId}|{StationName}|{e.Message}", vm, StringComparison.Ordinal);
        // 手动报警清除/复位回原失败不再另发第二张卡（context 写 ErrorMessage 已由收口路径呈现）
        Assert.DoesNotContain("RaiseOperationFailure(_context.ErrorMessage", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeView_ShowsStaticInspectionColumnsAndHasNoElapsedTimer()
    {
        string xaml = ReadUiViews("ServoPressStationView.xaml");
        // 静态点检列：压接位置 / 压力下限 / 压力上限 / 保压时间 + 实测压力 + 结果
        Assert.Contains("SP_Col_PressPosition", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding PressPositionText}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("SP_Col_PressureMin", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding PressureMinText}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("SP_Col_PressureMax", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding PressureMaxText}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("SP_Col_HoldTime", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding HoldTimeText}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding MaxPressureText}\"", xaml, StringComparison.Ordinal);
        // 不再显示指令模式 / 目标位置 / 目标压力 / 结束位置 / 耗时列，也不再展示已用时间
        foreach (string removed in new[]
        {
            "SP_Col_Mode", "SP_Col_TargetPos", "SP_Col_TargetPressure", "SP_Col_EndPos", "SP_Col_Elapsed",
            "Binding=\"{Binding ModeText}\"", "TargetPositionText", "TargetPressureText", "EndPositionText", "ElapsedText",
            "HIP_ElapsedLabel"
        })
        {
            Assert.DoesNotContain(removed, xaml, StringComparison.Ordinal);
        }

        string vm = ReadUiViewModels("ServoPressStationViewModel.cs");
        Assert.DoesNotContain("_elapsedTimer", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("StartElapsedTimer", vm, StringComparison.Ordinal);
        Assert.DoesNotContain("ElapsedText", vm, StringComparison.Ordinal);

        string rowVm = ReadUiViewModels("ServoPressLiveStepRowViewModel.cs");
        Assert.Contains("PressPositionText", rowVm, StringComparison.Ordinal);
        Assert.Contains("PressureMinText", rowVm, StringComparison.Ordinal);
        Assert.Contains("PressureMaxText", rowVm, StringComparison.Ordinal);
        Assert.Contains("HoldTimeText", rowVm, StringComparison.Ordinal);
        Assert.DoesNotContain("ModeText", rowVm, StringComparison.Ordinal);
        Assert.DoesNotContain("EndPositionText", rowVm, StringComparison.Ordinal);
        Assert.DoesNotContain("ElapsedText", rowVm, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeViewModel_PrepopulatesDataChainPlaceholderFromOutputNodes()
    {
        string vm = ReadUiViewModels("ServoPressStationViewModel.cs");
        Assert.Contains("RebuildDataChainPlaceholder()", vm, StringComparison.Ordinal);
        // 与共享主页同口径：启用、未隐藏的 Output 节点按 SortNumber 升序占位
        Assert.Contains("n.Kind == NodeKind.Output && n.Enabled && !n.IsHidden", vm, StringComparison.Ordinal);
        Assert.Contains("OrderBy(n => n.SortNumber)", vm, StringComparison.Ordinal);
        Assert.Contains("new ServoPressDataChainResultRowViewModel(node)", vm, StringComparison.Ordinal);
        Assert.Contains("public ServoPressDataChainResultRowViewModel(GraphNode node)", vm, StringComparison.Ordinal);
        Assert.Contains("ValueText = \"-\";", vm, StringComparison.Ordinal);
        // 新测试开始 / 切换档案 / 档案重载 / 构造时都会重建占位
        Assert.True(Regex.Matches(vm, @"RebuildDataChainPlaceholder\(\);").Count >= 4);
        // 完成阶段仍以实际结果替换
        Assert.Contains("new ServoPressDataChainResultRowViewModel(item)", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeView_CollapsesBlankTriggerRowAboveStatusCard()
    {
        string xaml = ReadUiViews("ServoPressStationView.xaml");
        Assert.Contains("Visibility=\"{Binding HasTriggerInfo, Converter={StaticResource Boolean2VisibilityConverter}}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("converter:BooleanToVisibilityConverter x:Key=\"Boolean2VisibilityConverter\"", xaml, StringComparison.Ordinal);

        string vm = ReadUiViewModels("ServoPressStationViewModel.cs");
        Assert.Contains("public bool HasTriggerInfo =>", vm, StringComparison.Ordinal);
        Assert.Contains("!string.IsNullOrWhiteSpace(TriggerModeText) || !string.IsNullOrWhiteSpace(TriggerStatusText)", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void Popups_UseWorkAreaFitterToKeepTitleBarOnScreen()
    {
        string fitter = ReadRepoFile(@"client\AppFramework.UI\Controls\WindowWorkAreaFitter.cs");
        Assert.Contains("MonitorFromWindow", fitter, StringComparison.Ordinal);
        Assert.Contains("GetMonitorInfo", fitter, StringComparison.Ordinal);
        Assert.Contains("GetDpiForWindow", fitter, StringComparison.Ordinal);
        Assert.Contains("SetWindowPos", fitter, StringComparison.Ordinal);
        Assert.Contains("ClampPositionInWorkArea", fitter, StringComparison.Ordinal);

        // AntWindow 派生弹窗自动挂载
        Assert.Contains("WindowWorkAreaFitter.Attach(this);", ReadRepoFile(@"client\AppFramework.UI\Controls\AntWindow.xaml.cs"), StringComparison.Ordinal);
        // 普通 Window 弹窗显式挂载
        foreach (string path in new[]
        {
            @"client\AppFramework\View\Setting\ServerConnectionQuickWindow.xaml.cs",
            @"client\AppFramework\View\Licensing\LicenseActivationWindow.xaml.cs",
            @"client\AppFramework.UI\Controls\ProgramCrashTip.xaml.cs",
            @"client\AppFramework\View\SysUser\AvatarSettingsView.xaml.cs",
        })
        {
            Assert.Contains("WindowWorkAreaFitter.Attach(this);", ReadRepoFile(path), StringComparison.Ordinal);
        }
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
        // 绑定摘要不再拼接每条节点/步序明细，只保留条数与简短口径（避免顶部黄字越加越长）
        Assert.DoesNotContain("string.Join(\"；\", parts)", vm, StringComparison.Ordinal);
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
    public void ServoPressBranch_ExcludesGenericPlcTab()
    {
        // ModbusRtu 一旦回到压机分支的 PlcPlugins，ShowsPlcSettings（只看 Count>0）就会把无人使用的「PLC 连接」页签带回来。
        string plugins = ReadRepoFile(@"client\AppFramework\Composition\HardwarePlugins.cs");
        int rtu = plugins.IndexOf("ModbusRtuPlcPlugin.Instance", StringComparison.Ordinal);
        Assert.True(rtu > 0);
        int ifIdx = plugins.LastIndexOf("#if ", rtu, StringComparison.Ordinal);
        string ifLine = plugins[ifIdx..plugins.IndexOf('\n', ifIdx)];
        Assert.DoesNotContain("BRANCH_SERVOPRESS", ifLine, StringComparison.Ordinal);

        // 安装清单压机硬件段若仍写 ModbusRtu：既漏登记压机插件 Id（每次启动走「回退全量」Error），又把通用 PLC 重新放进侧载集合。
        string manifest = ReadRepoFile(@"client\installer\scripts\components.manifest.json");
        Assert.Contains("\"hardwareIds\": [ \"XinjeHpfServoPress\"", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("\"hardwareIds\": [ \"ModbusRtu\"", manifest, StringComparison.Ordinal);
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
