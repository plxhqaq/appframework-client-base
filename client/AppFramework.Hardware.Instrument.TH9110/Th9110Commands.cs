// ============================================================================
//  文件：Th9110Commands.cs
//  说明：TH9110 绝缘耐压测试仪 SCPI 指令表（本装配体家族的唯一指令来源：
//        驱动工程 Th9110Device 与功能页 Th9110PanelViewModel 都从此取命令，
//        现场要改拼写只动本文件）。
//        拼写口径（重要）：一律照抄《TH9110 使用说明书 VER1.6》第 5 章
//        「设置指令/查询指令」范例行的原文，不自行展开也不自行缩写助记符：
//        手册 5.2.1 的「●DISPlay ●FUNCtion ●SYSTem ●MMEM ●FETC」只是子系统
//        名称清单（FETC 本身就是短写），不能作为指令拼写依据；同一命令的
//        小标题行与范例行写法也不一致（如标题 FUNC:SOURce:STEP:DC:VOLT、
//        范例 FUNC:SOUR:STEP 1:DC:VOLT?），以范例行为准。
//        成对文件：AppFramework.Module.HipotTest/Th9110Commands.cs（模块不经
//        工程引用看到本表，故各留一份）——改动本表任一条拼写须同步那一份。
// ============================================================================

namespace AppFramework.Hardware.Instrument.TH9110;

/// <summary>TH9110 SCPI 指令常量（拼写取手册范例行原文）。</summary>
public static class Th9110Commands
{
    /// <summary>查询仪器标识（§5.2.8，返回 Tonghui,TH9110, Ver1.05；握手与心跳探测用）</summary>
    public const string Identity = "*IDN?";

    /// <summary>查询触发方式（§5.2.4.1，返回 0=手动 1=外部 2=总线）</summary>
    public const string TriggerModeQuery = "SYSTem:MEA:TRGMODE?";

    /// <summary>设置触发方式为总线（§5.2.4.1，仅总线模式响应总线启动命令）</summary>
    public const string TriggerModeSetBus = "SYSTem:MEA:TRGMODE 2";

    /// <summary>总线触发方式的返回值（与 <see cref="TriggerModeQuery"/> 配对）</summary>
    public const string TriggerModeBusValue = "2";

    /// <summary>查询自动返回测量结果状态（§5.2.7，返回 ON/OFF）</summary>
    public const string AutoFetchQuery = "FETCh:AUTO?";

    /// <summary>开启自动返回测量结果（§5.2.7，测试结束/每步完成自动回帧）</summary>
    public const string AutoFetchEnable = "FETCh:AUTO ON";

    /// <summary>查询显示页面（§5.2.2，返回 TEST/SETUP/SYST/FILE/MAIN）</summary>
    public const string DisplayPageQuery = "DISP:PAGE?";

    /// <summary>查询步进 1 直流耐压电压（§5.2.3.4，单位 V）</summary>
    public const string DcVoltageQuery = "FUNC:SOUR:STEP 1:DC:VOLT?";

    /// <summary>查询步进 1 直流耐压电流上限（§5.2.3.4，单位 mA）</summary>
    public const string DcCurrentUpperLimitQuery = "FUNC:SOUR:STEP 1:DC:UPPC?";

    /// <summary>查询步进 1 直流耐压测试时间（§5.2.3.4，单位 s）</summary>
    public const string DcTestTimeQuery = "FUNC:SOUR:STEP 1:DC:TTIM?";

    /// <summary>查询步进 1 绝缘电阻测试电压（§5.2.3.5，单位 V）</summary>
    public const string IrVoltageQuery = "FUNC:SOUR:STEP 1:IR:VOLT?";

    /// <summary>查询步进 1 绝缘电阻下限（§5.2.3.5，单位 MΩ）</summary>
    public const string IrResistanceLowerLimitQuery = "FUNC:SOUR:STEP 1:IR:LOWR?";

    /// <summary>查询步进 1 绝缘电阻测试时间（§5.2.3.5，单位 s）</summary>
    public const string IrTestTimeQuery = "FUNC:SOUR:STEP 1:IR:TTIM?";
}
