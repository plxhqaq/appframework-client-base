// ============================================================================
//  文件：TorqueTestEvents.cs
//  说明：扭力测试状态机的事件名与状态名常量。
//        状态流转：Wait --Start--> SequenceCheck --BarcodeVerified(需 PLC 11)-->
//        StartZeroCheck --ZeroCheckCompleted--> RunPositive --GoCompleted-->
//        RunNegative --BackCompleted--> Completed --Reset--> Wait；
//        待机轮询：Wait 轮询 PLC 采集标志（11→Start、1→PlcGoStarted 直达去程）；
//        清零检查入口：校验通过后仍留守等 PLC 采集标志 11，上位机不得自行推进；
//        异常路径：Run* --StopRequested--> Stop --Start--> SequenceCheck；
//        Run* --EmergencyStopRequested--> EmergencyStop --Reset--> Wait；
//        SequenceCheck --BarcodeInvalid/Reset--> Wait。
// ============================================================================

namespace AppFramework.Module.TorqueTest;

/// <summary>扭力测试状态机的状态名称常量</summary>
public static class TorqueTestStates
{
    /// <summary>等待启动（初始状态）</summary>
    public const string Wait = "Wait";

    /// <summary>序列号校验（扫码接收与码规则校验）</summary>
    public const string SequenceCheck = "SequenceCheck";

    /// <summary>启动前清零检查（扭矩清零/角度对齐；只能由 PLC 采集标志 11 驱动进入）</summary>
    public const string StartZeroCheck = "StartZeroCheck";

    /// <summary>去程测试（正向运行，收集 Go 曲线）</summary>
    public const string RunPositive = "RunPositive";

    /// <summary>回程测试（反向运行，收集 Back 曲线）</summary>
    public const string RunNegative = "RunNegative";

    /// <summary>测试完成（数据处理与结果判定）</summary>
    public const string Completed = "Completed";

    /// <summary>急停（传感器超量程/超时等异常）</summary>
    public const string EmergencyStop = "EmergencyStop";
}

/// <summary>扭力测试状态机的事件名称常量</summary>
public static class TorqueTestEvents
{
    /// <summary>启动测试（Wait/Stop → SequenceCheck，仅发起序列号校验）</summary>
    public const string Start = "Start";

    /// <summary>PLC 直接发起去程（Wait → RunPositive，待机轮询 CollectFlag==1 时触发）</summary>
    public const string PlcGoStarted = "PlcGoStarted";

    /// <summary>序列号校验通过且 PLC 已发采集标志 11（SequenceCheck → StartZeroCheck，清零检查的唯一入口）</summary>
    public const string BarcodeVerified = "BarcodeVerified";

    /// <summary>序列号校验失败/超时（SequenceCheck → Wait）</summary>
    public const string BarcodeInvalid = "BarcodeInvalid";

    /// <summary>清零检查完成（StartZeroCheck → RunPositive）</summary>
    public const string ZeroCheckCompleted = "ZeroCheckCompleted";

    /// <summary>去程完成（RunPositive → RunNegative）</summary>
    public const string GoCompleted = "GoCompleted";

    /// <summary>回程完成（RunNegative → Completed）</summary>
    public const string BackCompleted = "BackCompleted";

    /// <summary>停止请求（Run*/清零检查 → Wait 待机；不单设已停止态，停止行为即回待机）</summary>
    public const string StopRequested = "StopRequested";

    /// <summary>急停请求（Run* → EmergencyStop）</summary>
    public const string EmergencyStopRequested = "EmergencyStopRequested";

    /// <summary>复位（Completed/EmergencyStop/SequenceCheck → Wait）</summary>
    public const string Reset = "Reset";
}
