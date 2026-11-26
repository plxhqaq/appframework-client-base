// ============================================================================
//  文件：HipotTestEvents.cs
//  说明：绝缘耐压测试状态机的事件名与状态名常量。
//        状态流转：Wait --Start--> ScanCheck --ScanVerified--> Testing
//        --TestCompleted--> Completed --Reset--> Wait；
//        异常路径：ScanCheck --ScanInvalid/Reset--> Wait（条码不合规/超时/清空），
//        Testing --Reset--> Wait（仪器缺失/未连接/非总线模式/触发失败/无结果回退）。
//        与 TorqueTest 的差异：现场无 PLC，校验通过即自动进入测试（无等 PLC 采集标志闸门），
//        Completed 为结果驻留态（待清码/复位回待机），不自动复位。
// ============================================================================

namespace AppFramework.Module.HipotTest;

/// <summary>绝缘耐压测试状态机的状态名称常量</summary>
public static class HipotTestStates
{
    /// <summary>等待启动（初始状态/待机）</summary>
    public const string Wait = "Wait";

    /// <summary>条码校验（扫码接收与序列号规则校验）</summary>
    public const string ScanCheck = "ScanCheck";

    /// <summary>测试进行中（总线触发仪表两步测试并等待结果返回）</summary>
    public const string Testing = "Testing";

    /// <summary>测试完成（结果驻留，待清码/复位回待机）</summary>
    public const string Completed = "Completed";
}

/// <summary>绝缘耐压测试状态机的事件名称常量</summary>
public static class HipotTestEvents
{
    /// <summary>启动测试（Wait → ScanCheck，仅发起条码校验）</summary>
    public const string Start = "Start";

    /// <summary>条码校验通过（ScanCheck → Testing，现场无 PLC，校验通过即自动触发仪表测试）</summary>
    public const string ScanVerified = "ScanVerified";

    /// <summary>条码校验失败/超时（ScanCheck → Wait）</summary>
    public const string ScanInvalid = "ScanInvalid";

    /// <summary>测试完成（Testing → Completed；含超时兜底产出，结果由合成器判定）</summary>
    public const string TestCompleted = "TestCompleted";

    /// <summary>复位（Completed → Wait 清码回待机；Testing → Wait 仪器不可用等前置失败回退；ScanCheck → Wait 清空回退）</summary>
    public const string Reset = "Reset";
}
