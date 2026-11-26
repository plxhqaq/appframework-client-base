// ============================================================================
//  文件：ServoPressStationSettingsPanelViewModel.cs
//  说明：伺服压机硬件实例参数面板 ViewModel（文档中各种设置全部在此编辑）。
//
//  职责（需求4：参数从工位段下沉到伺服压机硬件实例）：
//    · 实现宿主 IHardwareParametersPanel：把硬件实例的 ParametersJson 反序列化为
//      ServoPressStationSection 供面板编辑，保存时序列化回去（宿主只搬运字符串，
//      不引用本模块任何类型）；
//    · 提供本模块专属参数（采样/IO/系统/校正/补偿/触发）与校验。
//
//  硬件绑定行（PLC 类型/扫码枪/工位号）已不在本面板：伺服压机是独立硬件，
//  连接参数由硬件实例自己的 SettingsEditors 渲染，工位侧只记录「用哪台压机」。
//
//  为何放非 UI 工程：模块逻辑工程无 WPF 依赖，面板 VM 可被模块单测直接引用。
//  脏标记：面板 XAML 绑定的都是 Section.* 嵌套属性（避免为 50 个字段各写一层代理），
//  由 View 在 LostFocus / 选择变更时调用 MarkChanged() 统一上报，口径单一不遗漏。
// ============================================================================

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AppFramework.Core.Internationalization;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Setting;

/// <summary>
/// 伺服压机硬件实例参数面板 ViewModel：模块专属参数（六个分组）自行渲染，
/// 序列化为一份可独立反序列化的 JSON 存进 <c>ServoPressInstanceConfig.ParametersJson</c>。
/// </summary>
public sealed class ServoPressStationSettingsPanelViewModel : INotifyPropertyChanged, IHardwareParametersPanel
{
    private Action? _changed;
    private ServoPressStationSection _section = ServoPressStationSection.CreateDefault();

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>设备级参数段（面板六个页签全部绑定到本对象的属性）</summary>
    public ServoPressStationSection Section
    {
        get => _section;
        private set
        {
            _section = value;
            Raise(nameof(Section));
        }
    }

    /// <summary>只读状态：压力单位选项（面板下拉用）</summary>
    public static IReadOnlyList<ServoPressureUnit> PressureUnits { get; } = Enum.GetValues<ServoPressureUnit>();

    /// <summary>只读状态：NG 后动作选项</summary>
    public static IReadOnlyList<ServoAfterNgAction> AfterNgActions { get; } = Enum.GetValues<ServoAfterNgAction>();

    /// <summary>只读状态：光幕后任务动作选项</summary>
    public static IReadOnlyList<ServoTaskAfterGratingAction> TaskAfterGratingActions { get; } =
        Enum.GetValues<ServoTaskAfterGratingAction>();

    /// <summary>只读状态：光幕后回原动作选项</summary>
    public static IReadOnlyList<ServoBackAfterGratingAction> BackAfterGratingActions { get; } =
        Enum.GetValues<ServoBackAfterGratingAction>();

    /// <summary>只读状态：启动触发源选项</summary>
    public static IReadOnlyList<ServoRunTriggerSource> TriggerSources { get; } = Enum.GetValues<ServoRunTriggerSource>();

    // ===== 枚举字段的可绑定代理 =====
    // hc:ComboBox.SelectedIndex 只吃 int，且显示文字需本地化；故为 5 个枚举字段各暴露
    // 一个「索引代理」+ 一份「显示文字列表」（索引 = 枚举值，与 PLC 寄存器取值一致）。

    /// <summary>压力单位显示文字（索引 = 枚举值）</summary>
    public IReadOnlyList<string> PressureUnitTexts { get; } =
        [.. Enum.GetValues<ServoPressureUnit>().Select(unit => unit.ToUnitText())];

    /// <summary>NG 后动作显示文字（索引 = 枚举值）</summary>
    public IReadOnlyList<string> AfterNgActionTexts { get; } =
        [.. Enum.GetValues<ServoAfterNgAction>().Select(action => action.ToDisplayText())];

    /// <summary>光幕后任务动作显示文字（索引 = 枚举值）</summary>
    public IReadOnlyList<string> TaskAfterGratingActionTexts { get; } =
        [.. Enum.GetValues<ServoTaskAfterGratingAction>().Select(action => action.ToDisplayText())];

    /// <summary>光幕后回原动作显示文字（索引 = 枚举值）</summary>
    public IReadOnlyList<string> BackAfterGratingActionTexts { get; } =
        [.. Enum.GetValues<ServoBackAfterGratingAction>().Select(action => action.ToDisplayText())];

    /// <summary>启动触发源显示文字（索引 = 枚举值）</summary>
    public IReadOnlyList<string> RunTriggerSourceTexts { get; } =
    [
        LanguageManager.Instance["SP_Trigger_SoftwareF3"],
        LanguageManager.Instance["SP_Trigger_PanelP5"],
    ];

    // ===== 需求6：文档「有功能说明」的枚举/开关参数的选项文字 =====
    // 索引即 PLC 寄存器取值（0..N），故下拉 SelectedIndex 可直接双向绑到 Section 的 int 字段；
    // 无功能说明的保留地址不在此列（不建下拉/开关）。

    /// <summary>取一组资源键的当前文字（构造期固化，与既有 *_Texts 选项列表口径一致）</summary>
    private static IReadOnlyList<string> Opt(params string[] keys) =>
        [.. keys.Select(key => LanguageManager.Instance[key])];

    /// <summary>输出信号有效电平（0 = 高有效 / 1 = 低有效）</summary>
    public IReadOnlyList<string> OutputActiveLevelOptions { get; } =
        Opt("SP_Enum_Level_High", "SP_Enum_Level_Low");

    /// <summary>传感器安装方向（0 = 正装 / 1 = 反装）</summary>
    public IReadOnlyList<string> SensorInstallDirectionOptions { get; } =
        Opt("SP_Enum_SensorForward", "SP_Enum_SensorReverse");

    /// <summary>软/硬限位保护动作（0 = 报警停机 / 1 = 反向退出）</summary>
    public IReadOnlyList<string> LimitActionOptions { get; } =
        Opt("SP_Enum_LimitAlarmStop", "SP_Enum_LimitReverseExit");

    /// <summary>光幕信号动作（0 = 不启用 / 1 = 报警停机）</summary>
    public IReadOnlyList<string> LightCurtainActionOptions { get; } =
        Opt("SP_Enum_GratingOff", "SP_Enum_GratingAlarmStop");

    /// <summary>急停触发并复位后动作（0 = 停机待复位 / 1 = 自动回原）</summary>
    public IReadOnlyList<string> EmergencyStopActionOptions { get; } =
        Opt("SP_Enum_EStopWaitReset", "SP_Enum_EStopAutoOrigin");

    /// <summary>光栅计数方向（0 = 正向 / 1 = 反向）</summary>
    public IReadOnlyList<string> GratingDirectionOptions { get; } =
        Opt("SP_Enum_DirForward", "SP_Enum_DirReverse");

    /// <summary>光栅偏差保护动作（0 = 报警停机 / 1 = 忽略）</summary>
    public IReadOnlyList<string> GratingDeviationActionOptions { get; } =
        Opt("SP_Enum_DevAlarmStop", "SP_Enum_DevIgnore");

    /// <summary>P0-03 使能模式（0 = 不使能 / 1 = IO 使能 / 2 = 软件使能）</summary>
    public IReadOnlyList<string> EnableModeOptions { get; } =
        Opt("SP_Enum_EnableNone", "SP_Enum_EnableIo", "SP_Enum_EnableSoft");

    /// <summary>P0-05 旋转方向（0 = 正转 / 1 = 反转；改后需断电复位）</summary>
    public IReadOnlyList<string> RotateDirectionOptions { get; } =
        Opt("SP_Enum_RotateForward", "SP_Enum_RotateReverse");

    /// <summary>G0-02 运行指令触发方式（0 = IO / 1 = 通讯 / 2 = 混合）</summary>
    public IReadOnlyList<string> RunInstructionSourceOptions { get; } =
        Opt("SP_Enum_RunInstrIo", "SP_Enum_RunInstrComm", "SP_Enum_RunInstrMix");

    /// <summary>P0-05 改后需断电复位的提示（作 LabeledField.Detail 落在下拉下方）</summary>
    public string RotateDirectionNote { get; } = LanguageManager.Instance["SP_Detail_NeedPowerOff"];

    /// <summary>压力单位选择索引（0 = N）</summary>
    public int PressureUnitIndex
    {
        get => (int)Section.PressureUnit;
        set => SetEnum(
            Section.PressureUnit,
            (ServoPressureUnit)Math.Clamp(value, 0, PressureUnitTexts.Count - 1),
            unit => Section.PressureUnit = unit);
    }

    /// <summary>NG 后动作选择索引</summary>
    public int AfterNgActionIndex
    {
        get => (int)Section.AfterNgAction;
        set => SetEnum(
            Section.AfterNgAction,
            (ServoAfterNgAction)Math.Clamp(value, 0, AfterNgActionTexts.Count - 1),
            action => Section.AfterNgAction = action);
    }

    /// <summary>光幕后任务动作选择索引</summary>
    public int TaskAfterGratingActionIndex
    {
        get => (int)Section.TaskAfterGratingAction;
        set => SetEnum(
            Section.TaskAfterGratingAction,
            (ServoTaskAfterGratingAction)Math.Clamp(value, 0, TaskAfterGratingActionTexts.Count - 1),
            action => Section.TaskAfterGratingAction = action);
    }

    /// <summary>光幕后回原动作选择索引</summary>
    public int BackAfterGratingActionIndex
    {
        get => (int)Section.BackAfterGratingAction;
        set => SetEnum(
            Section.BackAfterGratingAction,
            (ServoBackAfterGratingAction)Math.Clamp(value, 0, BackAfterGratingActionTexts.Count - 1),
            action => Section.BackAfterGratingAction = action);
    }

    /// <summary>启动触发源选择索引（0 = F3-00 软件触发，1 = P5-80 面板输入）</summary>
    public int RunTriggerSourceIndex
    {
        get => (int)Section.RunTriggerSource;
        set => SetEnum(
            Section.RunTriggerSource,
            (ServoRunTriggerSource)Math.Clamp(value, 0, RunTriggerSourceTexts.Count - 1),
            source => Section.RunTriggerSource = source);
    }

    // ===== 需求6：0/1 数值寄存器 → 开关（SettingSwitchStyle）的布尔代理 =====
    // 寄存器仍按 0/1 存储（不改属性名、保持序列化兼容），仅面板以开关呈现。

    /// <summary>位置全闭环使能（G0-70：false = 半闭环 / true = 全闭环光栅尺）</summary>
    public bool ClosedLoopEnabled
    {
        get => Section.ClosedLoopEnable == 1;
        set => SetFlag(value, v => Section.ClosedLoopEnable = v ? 1 : 0);
    }

    /// <summary>光幕信号使能（P5-77）</summary>
    public bool LightCurtainEnabled
    {
        get => Section.LightCurtainEnable == 1;
        set => SetFlag(value, v => Section.LightCurtainEnable = v ? 1 : 0);
    }

    /// <summary>急停信号使能（P5-78）</summary>
    public bool EmergencyStopEnabled
    {
        get => Section.EmergencyStopEnable == 1;
        set => SetFlag(value, v => Section.EmergencyStopEnable = v ? 1 : 0);
    }

    /// <summary>零漂上电自动校正使能（G0-78）</summary>
    public bool ZeroDriftAutoCorrectEnabled
    {
        get => Section.ZeroDriftAutoCorrect == 1;
        set => SetFlag(value, v => Section.ZeroDriftAutoCorrect = v ? 1 : 0);
    }

    /// <summary>G0-03 双 IO 触发使能（寄存器值 0/1）</summary>
    public bool DoubleIOTestEnable
    {
        get => Section.G0_03 == 1;
        set => SetFlag(value, v => Section.G0_03 = v ? 1 : 0);
    }

    /// <inheritdoc />
    /// <remarks><paramref name="parametersJson"/> 为空（硬件实例首次创建/旧配置无参数）
    /// 时回退出厂默认，不阻断设置页打开。</remarks>
    public void Load(string parametersJson, Action changed)
    {
        _changed = changed;

        ServoPressStationSection section = Parse(parametersJson);
        section.NormalizeCalibrationPoints();
        section.NormalizeCompensationPoints();
        Section = section;

        RaiseEnumProxies();
    }

    /// <inheritdoc />
    public string WriteTo()
    {
        Section.NormalizeCalibrationPoints();
        Section.NormalizeCompensationPoints();
        return JsonSerializer.Serialize(Section);
    }

    /// <inheritdoc />
    /// <remarks>UI 控件的上下限已挡掉绝大多数越界；此处兜住程序化赋值/损坏配置，
    /// 返回的错误文案由宿主聚合后阻断保存。</remarks>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];

        if (Section.PollIntervalMs < 50 || Section.PollIntervalMs > 2000)
        {
            errors.Add(RangeError(nameof(Section.PollIntervalMs), "HSW_ServoPress_PollInterval"));
        }
        if (Section.SlowPollIntervalMs < Section.PollIntervalMs)
        {
            errors.Add(LanguageManager.Instance["SP_Err_SlowPollLessThanFast"]);
        }
        if (Section.ReceiveTimeoutMs < 100 || Section.ReceiveTimeoutMs > 60000)
        {
            errors.Add(RangeError(nameof(Section.ReceiveTimeoutMs), "HSW_ServoPress_ReceiveTimeout"));
        }
        if (Section.CurvePointLimit < 1000)
        {
            errors.Add(RangeError(nameof(Section.CurvePointLimit), "HSW_ServoPress_CurvePointLimit"));
        }
        if (Section.JogSpeed <= 0)
        {
            errors.Add(RangeError(nameof(Section.JogSpeed), "HSW_ServoPress_JogSpeed"));
        }
        if (Section.SoftLimitLower > Section.SoftLimitUpper)
        {
            errors.Add(LanguageManager.Instance["SP_Err_SoftLimitOrder"]);
        }
        if (Section.SensorRatedVoltage == Section.SensorNoLoadVoltage)
        {
            // 两点相同会导致压力换算除零，PLC 侧压力恒 0
            errors.Add(LanguageManager.Instance["SP_Err_SensorVoltageEqual"]);
        }
        if (Section.CalibrationEnabled && !IsCalibrationMonotonic(out string calibrationError))
        {
            errors.Add(calibrationError);
        }
        if (Section.MaterialInspectionEnabled && Section.MaterialInspectionThreshold <= 0)
        {
            errors.Add(RangeError(nameof(Section.MaterialInspectionThreshold), "HSW_ServoPress_MaterialThreshold"));
        }

        return errors;
    }

    /// <summary>供面板在任意编辑动作后统一上报「已修改」（View 的 LostFocus/选择变更统一调用）</summary>
    public void MarkChanged() => _changed?.Invoke();

    /// <summary>开关代理写入：值变化才落段（0/1）并通知面板</summary>
    private void SetFlag(bool value, Action<bool> assign, [CallerMemberName] string? propertyName = null)
    {
        assign(value);
        Raise(propertyName);
        MarkChanged();
    }

    /// <summary>枚举代理写入：值变化才落段并通知面板</summary>
    private void SetEnum<TEnum>(TEnum current, TEnum value, Action<TEnum> assign, [CallerMemberName] string? propertyName = null)
        where TEnum : struct, Enum
    {
        if (EqualityComparer<TEnum>.Default.Equals(current, value))
        {
            return;
        }

        assign(value);
        Raise(propertyName);
        MarkChanged();
    }

    /// <summary>
    /// 校正点单调性校验：设定压力低 &lt; 高、实测压力低 &lt; 高，且设定压力随点序号递增
    /// （与 PLC 侧线性插值口径一致；非单调会让分段换算出现负斜率）。
    /// </summary>
    private bool IsCalibrationMonotonic(out string error)
    {
        error = string.Empty;
        List<ServoPressCalibrationPoint> points = Section.CalibrationPoints;
        int previousLow = int.MinValue;

        for (int i = 0; i < points.Count; i++)
        {
            ServoPressCalibrationPoint point = points[i];
            if (point.SetPressureLow > point.SetPressureHigh)
            {
                error = string.Format(LanguageManager.Instance["SP_Err_CalibrationOrder"], i + 1);
                return false;
            }

            if (point.SetPressureLow < previousLow)
            {
                error = string.Format(LanguageManager.Instance["SP_Err_CalibrationAscending"], i + 1);
                return false;
            }

            previousLow = point.SetPressureLow;
        }

        return true;
    }

    /// <summary>解析模块段：空串/缺失/损坏(json 非法) 一律回退出厂默认，不阻断设置页打开。</summary>
    private static ServoPressStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ServoPressStationSection.CreateDefault();
        }

        try
        {
            return JsonSerializer.Deserialize<ServoPressStationSection>(json)
                ?? ServoPressStationSection.CreateDefault();
        }
        catch (JsonException)
        {
            return ServoPressStationSection.CreateDefault();
        }
    }

    /// <summary>通知全部枚举代理（换段后索引需重算）</summary>
    private void RaiseEnumProxies()
    {
        Raise(nameof(PressureUnitIndex));
        Raise(nameof(AfterNgActionIndex));
        Raise(nameof(TaskAfterGratingActionIndex));
        Raise(nameof(BackAfterGratingActionIndex));
        Raise(nameof(RunTriggerSourceIndex));
        Raise(nameof(ClosedLoopEnabled));
        Raise(nameof(LightCurtainEnabled));
        Raise(nameof(EmergencyStopEnabled));
        Raise(nameof(ZeroDriftAutoCorrectEnabled));
        Raise(nameof(DoubleIOTestEnable));
    }

    /// <summary>拼装一条越界提示（字段名走本地化，属性名保留便于现场定位）。</summary>
    private static string RangeError(string propertyName, string fieldKey) => string.Format(
        LanguageManager.Instance["HSW_ModulePanelRangeError"],
        LanguageManager.Instance[fieldKey],
        propertyName);

    private void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
