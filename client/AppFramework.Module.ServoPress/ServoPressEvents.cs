// ============================================================================
//  文件：ServoPressEvents.cs
//  说明：伺服压机状态机的状态名与事件名常量。
//        状态流转：Wait --Start--> ScanCheck --ScanVerified--> Download
//        --Downloaded--> Running --RunCompleted--> Completed --Reset--> Wait；
//        异常路径：ScanCheck --ScanInvalid/Reset--> Wait（条码不合规/超时/清空），
//        Download --DownloadFailed--> Wait（无步序/PLC 未连接/下发关键失败），
//        Running --Reset/PlcLost--> Wait（急停/暂停/光幕/伺服故障/超时/通讯中断）。
// ============================================================================

namespace AppFramework.Module.ServoPress;

/// <summary>伺服压机状态机的状态名称常量</summary>
public static class ServoPressStates
{
    /// <summary>等待启动（初始状态/待机）</summary>
    public const string Wait = "Wait";

    /// <summary>条码校验（扫码接收与序列号规则校验）</summary>
    public const string ScanCheck = "ScanCheck";

    /// <summary>参数下发（工位设置段 + 档案步序写入 PLC，清报警并伺服使能）</summary>
    public const string Download = "Download";

    /// <summary>测试运行（采样步序/压力/位置，逐步切片并采集曲线）</summary>
    public const string Running = "Running";

    /// <summary>测试完成（结果驻留，待清码/复位回待机）</summary>
    public const string Completed = "Completed";
}

/// <summary>伺服压机状态机的事件名称常量</summary>
public static class ServoPressEvents
{
    /// <summary>启动（Wait → ScanCheck，仅发起条码校验）</summary>
    public const string Start = "Start";

    /// <summary>条码校验通过（ScanCheck → Download）</summary>
    public const string ScanVerified = "ScanVerified";

    /// <summary>条码校验失败/超时（ScanCheck → Wait）</summary>
    public const string ScanInvalid = "ScanInvalid";

    /// <summary>参数下发完成（Download → Running；已清报警、使能并发出运行触发）</summary>
    public const string Downloaded = "Downloaded";

    /// <summary>参数下发失败（Download → Wait；无步序/PLC 未连接/关键写入失败）</summary>
    public const string DownloadFailed = "DownloadFailed";

    /// <summary>测试完成（Running → Completed；含超时/异常终止兜底产出）</summary>
    public const string RunCompleted = "RunCompleted";

    /// <summary>复位（Completed → Wait 清码回待机；其他状态回退待机）</summary>
    public const string Reset = "Reset";

    /// <summary>PLC 通讯中断/离线（Running → Wait；不产出产品结果，仅提示）</summary>
    public const string PlcLost = "PlcLost";
}
