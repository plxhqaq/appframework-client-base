// ============================================================================
//  文件：ServoPressStepEnums.cs
//  说明：伺服压机步序枚举（全量迁移自老程序 ServoDriverStepTypes.cs）。
//        取值范围与 PLC 寄存器一致；显示文字一律改为资源键（SP_Enum_*），
//        由 UI 层经 LanguageManager 取词（语言切换即时生效，逻辑层无文案）。
// ============================================================================

using AppFramework.Core.Internationalization;

namespace AppFramework.Module.ServoPress.Models;

/// <summary>步序触发条件（H 区 +0）</summary>
public enum ServoStepTriggerCondition
{
    /// <summary>自动触发</summary>
    Auto = 0,

    /// <summary>启动运行信号触发</summary>
    StartSignalTrigger = 1,

    /// <summary>独立参数触发</summary>
    ParameterTrigger = 2,
}

/// <summary>步序指令模式（H 区 +1）</summary>
public enum ServoStepInstructionMode
{
    /// <summary>不启用</summary>
    Disable = 0,

    /// <summary>位置模式</summary>
    PositionMode = 1,

    /// <summary>压力模式</summary>
    PressureMode = 2,

    /// <summary>速度模式</summary>
    SpeedMode = 3,

    /// <summary>等待模式</summary>
    WaitMode = 4,

    /// <summary>END-寻原</summary>
    EndToOriginal = 5,

    /// <summary>END-回到指定位置</summary>
    EndToTargetLocation = 6,
}

/// <summary>步序完成条件（H 区 +2）</summary>
public enum ServoStepCompletionCondition
{
    /// <summary>外部信号</summary>
    ExternalSignalInput = 0,

    /// <summary>位置到达</summary>
    ReachTheTargetPosition = 1,

    /// <summary>压力模式:时间到达；速度模式:压力到达</summary>
    ReachTheTimeOrReachThePressure = 2,
}

/// <summary>步序完成输出信号（H 区 +8，SO0..SO7）</summary>
public enum ServoStepCompletedOutputSignal
{
    /// <summary>SO0</summary>
    SO0 = 0,

    /// <summary>SO1</summary>
    SO1 = 1,

    /// <summary>SO2</summary>
    SO2 = 2,

    /// <summary>SO3</summary>
    SO3 = 3,

    /// <summary>SO4</summary>
    SO4 = 4,

    /// <summary>SO5</summary>
    SO5 = 5,

    /// <summary>SO6</summary>
    SO6 = 6,

    /// <summary>SO7</summary>
    SO7 = 7,
}

/// <summary>步序位置模式（H 区 +10）</summary>
public enum ServoStepPositionMode
{
    /// <summary>绝对位置</summary>
    AbsolutePosition = 0,

    /// <summary>相对位置</summary>
    RelativePosition = 1,
}

/// <summary>伺服状态（读 5377）</summary>
public enum ServoDriverState
{
    /// <summary>未使能状态</summary>
    Disable = 0,

    /// <summary>自动模式——待机状态</summary>
    StandbyAuto = 1,

    /// <summary>手动模式——待机状态</summary>
    StandbyManual = 2,

    /// <summary>点动上行</summary>
    JogUpward = 3,

    /// <summary>点动下行</summary>
    JogDownward = 4,

    /// <summary>目标位置接近中</summary>
    ApproachingTheTargetPosition = 10,

    /// <summary>PID 建压中</summary>
    PidBuildUpPressure = 11,

    /// <summary>PID 压力维持中</summary>
    PidMaintainedPressure = 12,

    /// <summary>匀速下压中</summary>
    ConstantPressureDown = 13,

    /// <summary>位置维持中</summary>
    MaintainedPosition = 14,

    /// <summary>任务完成，等待下一步序中</summary>
    WaitForNextStep = 20,

    /// <summary>回退中</summary>
    GoBack = 21,

    /// <summary>回原中</summary>
    GoBackToOriginal = 22,

    /// <summary>产品 NG</summary>
    ProductNg = 30,

    /// <summary>暂停中</summary>
    Pause = 31,

    /// <summary>急停触发</summary>
    EmergencyStop = 32,

    /// <summary>光幕触发</summary>
    LightCurtainTrigger = 33,

    /// <summary>伺服故障</summary>
    ServoError = 40,
}

/// <summary>
/// 伺服故障码（读 5380）。
/// <para>码位来源：《XINJE HPF 伺服专机（伺服压机）参数表》故障码表。
/// 该表新增/调整码位时，只改本枚举与 <see cref="ServoPressEnumText"/> 的字典表
/// + 两套 resx 的 SP_Enum_Fault_* 键，不必改动任何控制流；未知码由
/// ToFaultDisplayText 兜底显示码值。</para>
/// </summary>
public enum ServoDriverErrorCode
{
    /// <summary>正常状态</summary>
    NormalState = 0,

    /// <summary>超越上限位（软限位）</summary>
    ExceedingTheUpperSoftLimit = 1,

    /// <summary>超越下限位（软限位）</summary>
    ExceedingTheLowerSoftLimit = 2,

    /// <summary>光幕触发</summary>
    LightCurtainTrigger = 3,

    /// <summary>急停触发</summary>
    EmergencyStop = 4,

    /// <summary>回原错误</summary>
    BackToOriginalError = 5,

    /// <summary>压力反馈超量程</summary>
    PressureFeedbackOutOfRange = 6,

    /// <summary>任务参数错误</summary>
    TaskParameterError = 7,

    /// <summary>伺服故障</summary>
    ServoError = 9,

    /// <summary>任务暂停</summary>
    TaskPause = 10,

    /// <summary>任务终止</summary>
    TaskTermination = 11,

    /// <summary>压力维持时间超限</summary>
    PressureMaintainingTimeExceededTheLimit = 12,

    /// <summary>自动运行中切换到手动模式</summary>
    SwitchToManualModeInAutoMode = 13,

    /// <summary>超越上限位（硬限位）</summary>
    ExceedingTheUpperHardLimit = 14,

    /// <summary>超越下限位（硬限位）</summary>
    ExceedingTheLowerHardLimit = 15,

    /// <summary>超越上限位（软硬限位同时触发）</summary>
    ExceedingTheUpperSoftHardLimit = 16,

    /// <summary>超越下限位（软硬限位同时触发）</summary>
    ExceedingTheLowerSoftHardLimit = 17,

    /// <summary>触发全局压力保护</summary>
    TriggerGlobalPressureProtection = 18,

    /// <summary>本步序压力过高</summary>
    StepPressureTooHigh = 40,

    /// <summary>本步序压力过低</summary>
    StepPressureTooLow = 41,

    /// <summary>本步序位置过大</summary>
    StepPositionTooLarge = 42,

    /// <summary>本步序位置过小</summary>
    StepPositionTooSmall = 43,

    /// <summary>卡控状态下触发启动运行</summary>
    StartRunningWhenStuck = 50,

    /// <summary>无物料</summary>
    StartNoProduct = 51,
}

/// <summary>产品 NG 后动作（G0 区）</summary>
public enum ServoAfterNgAction
{
    /// <summary>手动复位回原</summary>
    ManuallyResetToOriginal = 0,

    /// <summary>自动复位回原</summary>
    AutoResetToOriginal = 1,

    /// <summary>自动执行 END 动作</summary>
    AutoPerformEndAction = 2,

    /// <summary>进入待机状态</summary>
    WaitForNextStep = 3,
}

/// <summary>光幕触发后任务动作（G0 区）</summary>
public enum ServoTaskAfterGratingAction
{
    /// <summary>进入 NG 状态，执行 NG 后动作</summary>
    GoToNgAction = 0,

    /// <summary>自动继续任务</summary>
    AutoContinueTask = 1,

    /// <summary>暂停等待</summary>
    PauseTask = 2,
}

/// <summary>光幕触发后回原动作（G0 区）</summary>
public enum ServoBackAfterGratingAction
{
    /// <summary>回原时光幕不生效</summary>
    DisableGratingAlarm = 0,

    /// <summary>自动继续回原</summary>
    ContinueGoToOrigin = 1,

    /// <summary>暂停等待</summary>
    Pause = 2,
}

/// <summary>压力显示单位（工位设置面板选择，上传 unit 与本枚举一致）</summary>
public enum ServoPressureUnit
{
    /// <summary>牛</summary>
    N = 0,

    /// <summary>千克力</summary>
    Kgf = 1,

    /// <summary>千牛</summary>
    KN = 2,

    /// <summary>巴</summary>
    Bar = 3,

    /// <summary>兆帕</summary>
    MPa = 4,
}

/// <summary>
/// 枚举 → 资源键 / 显示文字（全部经 <see cref="LanguageManager"/> 取词，缺键回退枚举名）。
/// </summary>
public static class ServoPressEnumText
{
    /// <summary>单位文本（上传/界面共用，技术符号不翻译）</summary>
    public static string ToUnitText(this ServoPressureUnit unit) => unit switch
    {
        ServoPressureUnit.N => "N",
        ServoPressureUnit.Kgf => "kgf",
        ServoPressureUnit.KN => "kN",
        ServoPressureUnit.Bar => "Bar",
        ServoPressureUnit.MPa => "MPa",
        _ => "N",
    };

    /// <summary>触发条件显示文字</summary>
    public static string ToDisplayText(this ServoStepTriggerCondition value) => Lookup(value switch
    {
        ServoStepTriggerCondition.Auto => "SP_Enum_Trigger_Auto",
        ServoStepTriggerCondition.StartSignalTrigger => "SP_Enum_Trigger_StartSignal",
        _ => "SP_Enum_Trigger_Parameter",
    }, value.ToString());

    /// <summary>指令模式显示文字</summary>
    public static string ToDisplayText(this ServoStepInstructionMode value) => Lookup(value switch
    {
        ServoStepInstructionMode.Disable => "SP_Enum_Mode_Disable",
        ServoStepInstructionMode.PositionMode => "SP_Enum_Mode_Position",
        ServoStepInstructionMode.PressureMode => "SP_Enum_Mode_Pressure",
        ServoStepInstructionMode.SpeedMode => "SP_Enum_Mode_Speed",
        ServoStepInstructionMode.WaitMode => "SP_Enum_Mode_Wait",
        ServoStepInstructionMode.EndToOriginal => "SP_Enum_Mode_EndOrigin",
        _ => "SP_Enum_Mode_EndTarget",
    }, value.ToString());

    /// <summary>完成条件显示文字</summary>
    public static string ToDisplayText(this ServoStepCompletionCondition value) => Lookup(value switch
    {
        ServoStepCompletionCondition.ExternalSignalInput => "SP_Enum_Complete_External",
        ServoStepCompletionCondition.ReachTheTargetPosition => "SP_Enum_Complete_Position",
        _ => "SP_Enum_Complete_TimeOrPressure",
    }, value.ToString());

    /// <summary>位置模式显示文字</summary>
    public static string ToDisplayText(this ServoStepPositionMode value) => Lookup(value switch
    {
        ServoStepPositionMode.AbsolutePosition => "SP_Enum_Pos_Absolute",
        _ => "SP_Enum_Pos_Relative",
    }, value.ToString());

    /// <summary>伺服状态显示文字</summary>
    public static string ToDisplayText(this ServoDriverState value) => Lookup(value switch
    {
        ServoDriverState.Disable => "SP_Enum_State_Disable",
        ServoDriverState.StandbyAuto => "SP_Enum_State_StandbyAuto",
        ServoDriverState.StandbyManual => "SP_Enum_State_StandbyManual",
        ServoDriverState.JogUpward => "SP_Enum_State_JogUp",
        ServoDriverState.JogDownward => "SP_Enum_State_JogDown",
        ServoDriverState.ApproachingTheTargetPosition => "SP_Enum_State_Approaching",
        ServoDriverState.PidBuildUpPressure => "SP_Enum_State_PidBuild",
        ServoDriverState.PidMaintainedPressure => "SP_Enum_State_PidMaintain",
        ServoDriverState.ConstantPressureDown => "SP_Enum_State_ConstantDown",
        ServoDriverState.MaintainedPosition => "SP_Enum_State_MaintainPosition",
        ServoDriverState.WaitForNextStep => "SP_Enum_State_WaitNext",
        ServoDriverState.GoBack => "SP_Enum_State_GoBack",
        ServoDriverState.GoBackToOriginal => "SP_Enum_State_GoOrigin",
        ServoDriverState.ProductNg => "SP_Enum_State_ProductNg",
        ServoDriverState.Pause => "SP_Enum_State_Pause",
        ServoDriverState.EmergencyStop => "SP_Enum_State_EmergencyStop",
        ServoDriverState.LightCurtainTrigger => "SP_Enum_State_LightCurtain",
        _ => "SP_Enum_State_ServoError",
    }, value.ToString());

    /// <summary>故障码文字资源键字典（码值 → 资源键；新增码位只需在此加一行）</summary>
    private static readonly IReadOnlyDictionary<ServoDriverErrorCode, string> FaultResourceKeys =
        new Dictionary<ServoDriverErrorCode, string>
        {
            [ServoDriverErrorCode.NormalState] = "SP_Enum_Fault_None",
            [ServoDriverErrorCode.ExceedingTheUpperSoftLimit] = "SP_Enum_Fault_UpperSoft",
            [ServoDriverErrorCode.ExceedingTheLowerSoftLimit] = "SP_Enum_Fault_LowerSoft",
            [ServoDriverErrorCode.LightCurtainTrigger] = "SP_Enum_Fault_LightCurtain",
            [ServoDriverErrorCode.EmergencyStop] = "SP_Enum_Fault_EmergencyStop",
            [ServoDriverErrorCode.BackToOriginalError] = "SP_Enum_Fault_BackOrigin",
            [ServoDriverErrorCode.PressureFeedbackOutOfRange] = "SP_Enum_Fault_PressureRange",
            [ServoDriverErrorCode.TaskParameterError] = "SP_Enum_Fault_TaskParam",
            [ServoDriverErrorCode.ServoError] = "SP_Enum_Fault_Servo",
            [ServoDriverErrorCode.TaskPause] = "SP_Enum_Fault_TaskPause",
            [ServoDriverErrorCode.TaskTermination] = "SP_Enum_Fault_TaskStop",
            [ServoDriverErrorCode.PressureMaintainingTimeExceededTheLimit] = "SP_Enum_Fault_PressureTime",
            [ServoDriverErrorCode.SwitchToManualModeInAutoMode] = "SP_Enum_Fault_SwitchManual",
            [ServoDriverErrorCode.ExceedingTheUpperHardLimit] = "SP_Enum_Fault_UpperHard",
            [ServoDriverErrorCode.ExceedingTheLowerHardLimit] = "SP_Enum_Fault_LowerHard",
            [ServoDriverErrorCode.ExceedingTheUpperSoftHardLimit] = "SP_Enum_Fault_UpperSoftHard",
            [ServoDriverErrorCode.ExceedingTheLowerSoftHardLimit] = "SP_Enum_Fault_LowerSoftHard",
            [ServoDriverErrorCode.TriggerGlobalPressureProtection] = "SP_Enum_Fault_GlobalPressure",
            [ServoDriverErrorCode.StepPressureTooHigh] = "SP_Enum_Fault_StepPressureHigh",
            [ServoDriverErrorCode.StepPressureTooLow] = "SP_Enum_Fault_StepPressureLow",
            [ServoDriverErrorCode.StepPositionTooLarge] = "SP_Enum_Fault_StepPosLarge",
            [ServoDriverErrorCode.StepPositionTooSmall] = "SP_Enum_Fault_StepPosSmall",
            [ServoDriverErrorCode.StartRunningWhenStuck] = "SP_Enum_Fault_Stuck",
            [ServoDriverErrorCode.StartNoProduct] = "SP_Enum_Fault_NoProduct",
        };

    /// <summary>
    /// 故障码显示文字（字典表驱动）：本次定义之外的码返回空串，
    /// 由 <see cref="ToFaultDisplayText"/> 负责补充“未知故障码”文案。
    /// </summary>
    public static string ToDisplayText(this ServoDriverErrorCode value) =>
        FaultResourceKeys.TryGetValue(value, out string? key)
            ? Lookup(key, value.ToString())
            : string.Empty;

    /// <summary>
    /// 故障码完整显示文本（主页与调试页统一入口）：
    /// 0 = “无故障”；已定义码 = “码 中文”；未定义码 = “未知故障码 N”。
    /// </summary>
    /// <param name="code">PLC 故障码（5380 / 5427 读回值）</param>
    public static string ToFaultDisplayText(int code)
    {
        if (code == 0)
        {
            return LanguageManager.Instance["SP_Enum_Fault_None"];
        }

        string text = ((ServoDriverErrorCode)code).ToDisplayText();
        return string.IsNullOrEmpty(text)
            ? string.Format(LanguageManager.Instance["SP_Enum_Fault_Unknown"], code)
            : $"{code} {text}";
    }

    /// <summary>NG 后动作显示文字</summary>
    public static string ToDisplayText(this ServoAfterNgAction value) => Lookup(value switch
    {
        ServoAfterNgAction.ManuallyResetToOriginal => "SP_Enum_NgManualOrigin",
        ServoAfterNgAction.AutoResetToOriginal => "SP_Enum_NgAutoOrigin",
        ServoAfterNgAction.AutoPerformEndAction => "SP_Enum_NgAutoEnd",
        _ => "SP_Enum_NgWait",
    }, value.ToString());

    /// <summary>光幕后任务动作显示文字</summary>
    public static string ToDisplayText(this ServoTaskAfterGratingAction value) => Lookup(value switch
    {
        ServoTaskAfterGratingAction.GoToNgAction => "SP_Enum_GratingToNg",
        ServoTaskAfterGratingAction.AutoContinueTask => "SP_Enum_GratingContinue",
        _ => "SP_Enum_GratingPause",
    }, value.ToString());

    /// <summary>光幕后回原动作显示文字</summary>
    public static string ToDisplayText(this ServoBackAfterGratingAction value) => Lookup(value switch
    {
        ServoBackAfterGratingAction.DisableGratingAlarm => "SP_Enum_GratingDisable",
        ServoBackAfterGratingAction.ContinueGoToOrigin => "SP_Enum_GratingContinueOrigin",
        _ => "SP_Enum_GratingBackPause",
    }, value.ToString());

    /// <summary>按资源键取词，缺键/空值回退默认文字</summary>
    private static string Lookup(string key, string fallback) =>
        LanguageManager.Instance.TryGet(key) ?? fallback;
}
