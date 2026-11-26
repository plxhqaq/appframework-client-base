// ============================================================================
//  文件：Th9110Commands.cs
//  说明：绝缘耐压测试模块使用的 TH9110 SCPI 指令表（本装配体家族的唯一指令
//        来源：状态机 TestingState 与调试卡片 HipotTestDebugPanelViewModel 都
//        从此取命令，现场要改拼写只动本文件）。
//        拼写口径（重要）：一律照抄《TH9110 使用说明书 VER1.6》第 5 章
//        「设置指令/查询指令」范例行的原文，不自行展开也不自行缩写助记符：
//        手册 5.2.1 的「●DISPlay ●FUNCtion ●SYSTem ●MMEM ●FETC」只是子系统
//        名称清单（FETC 本身就是短写），不能作为指令拼写依据；同一命令的
//        小标题行与范例行写法也不一致（如标题 FUNC:SOURce:STEP:DC:VOLT、
//        范例 FUNC:SOUR:STEP 1:DC:VOLT?），以范例行为准。
//        成对文件：AppFramework.Hardware.Instrument.TH9110/Th9110Commands.cs
//        （模块与驱动工程之间无工程引用，故各留一份）——改动本表任一条拼写
//        须同步那一份，反之亦然。
// ============================================================================

namespace AppFramework.Module.HipotTest;

/// <summary>TH9110 SCPI 指令常量（拼写取手册范例行原文）。</summary>
public static class Th9110Commands
{
    /// <summary>查询仪器标识（§5.2.8，返回 Tonghui,TH9110, Ver1.05；调试卡片「读状态」用）</summary>
    public const string Identity = "*IDN?";

    /// <summary>启动测试（§5.2.8，无响应；仅触发方式为总线时有效）</summary>
    public const string StartTest = "FUNC:START";

    /// <summary>获取测试结果（§5.2.7，仪器收到后自动发出所有步骤结果直到测试结束）</summary>
    public const string FetchResults = "FETCh?";

    /// <summary>查询触发方式（§5.2.4.1，返回 0=手动 1=外部 2=总线）</summary>
    public const string TriggerModeQuery = "SYSTem:MEA:TRGMODE?";

    /// <summary>总线触发方式的返回值（与 <see cref="TriggerModeQuery"/> 配对，仅该模式响应 <see cref="StartTest"/>）</summary>
    public const string TriggerModeBusValue = "2";
}
