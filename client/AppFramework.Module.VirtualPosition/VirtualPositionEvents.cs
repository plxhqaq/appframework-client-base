// ============================================================================
//  文件：VirtualPositionEvents.cs
//  说明：虚位测试状态机的事件名与状态名常量。
//        状态流转（三段，忠实移植旧虚位程序 Positive/Negative/PositiveBack）：
//        Wait --Start--> SequenceCheck --BarcodeVerified(需 PLC 11)-->
//        StartZeroCheck --ZeroCheckCompleted--> RunPositive(去程 Go)--GoCompleted-->
//        RunNegative(回程 Back)--BackCompleted--> RunPositiveBack(二次去程 Go2)
//        --PositiveBackCompleted--> Completed --Reset--> Wait；
//        待机轮询：Wait 轮询 PLC 采集标志（11→Start、1→PlcGoStarted 直达去程）；
//        异常路径：Run*/清零检查 --StopRequested--> Wait；
//        Run*/清零检查 --EmergencyStopRequested--> EmergencyStop --Reset--> Wait。
//        虚位测量需两次同向接近（Go 与 Go2）比较等载荷下的角度间隙，故比扭力多一段
//        二次去程；PLC 采集标志时序为 去程完成=2、回程完成=1、二次去程完成=4。
//        TestType（过载/疲劳）与下降沿选项在档案段承载、由数据链图差异化判定。
// ============================================================================

namespace AppFramework.Module.VirtualPosition;

/// <summary>虚位测试状态机的状态名称常量</summary>
public static class VirtualPositionStates
{
    /// <summary>等待启动（初始状态）</summary>
    public const string Wait = "Wait";

    /// <summary>序列号校验（扫码接收与码规则校验）</summary>
    public const string SequenceCheck = "SequenceCheck";

    /// <summary>启动前清零检查（力清零/角度对齐；只能由 PLC 采集标志 11 驱动进入）</summary>
    public const string StartZeroCheck = "StartZeroCheck";

    /// <summary>去程测试（正向运行，收集 Go 曲线）</summary>
    public const string RunPositive = "RunPositive";

    /// <summary>回程测试（反向运行，收集 Back 曲线）</summary>
    public const string RunNegative = "RunNegative";

    /// <summary>二次去程测试（回程后再次正向运行，收集 Go2 曲线；虚位判定的第二路同向接近）</summary>
    public const string RunPositiveBack = "RunPositiveBack";

    /// <summary>测试完成（数据处理与结果判定）</summary>
    public const string Completed = "Completed";

    /// <summary>急停（传感器超量程/超时等异常）</summary>
    public const string EmergencyStop = "EmergencyStop";
}

/// <summary>虚位测试状态机的事件名称常量</summary>
public static class VirtualPositionEvents
{
    /// <summary>启动测试（Wait → SequenceCheck，仅发起序列号校验）</summary>
    public const string Start = "Start";

    /// <summary>PLC 直接发起去程（Wait → RunPositive，待机轮询 CollectFlag==1 时触发）</summary>
    public const string PlcGoStarted = "PlcGoStarted";

    /// <summary>序列号校验通过且 PLC 已发采集标志 11（SequenceCheck → StartZeroCheck）</summary>
    public const string BarcodeVerified = "BarcodeVerified";

    /// <summary>序列号校验失败/超时（SequenceCheck → Wait）</summary>
    public const string BarcodeInvalid = "BarcodeInvalid";

    /// <summary>清零检查完成（StartZeroCheck → RunPositive）</summary>
    public const string ZeroCheckCompleted = "ZeroCheckCompleted";

    /// <summary>去程完成（RunPositive → RunNegative）</summary>
    public const string GoCompleted = "GoCompleted";

    /// <summary>回程完成（RunNegative → RunPositiveBack，PLC 采集标志==1）</summary>
    public const string BackCompleted = "BackCompleted";

    /// <summary>二次去程完成（RunPositiveBack → Completed，PLC 采集标志==4）</summary>
    public const string PositiveBackCompleted = "PositiveBackCompleted";

    /// <summary>停止请求（Run*/清零检查 → Wait 待机）</summary>
    public const string StopRequested = "StopRequested";

    /// <summary>急停请求（Run* → EmergencyStop）</summary>
    public const string EmergencyStopRequested = "EmergencyStopRequested";

    /// <summary>复位（Completed/EmergencyStop/SequenceCheck → Wait）</summary>
    public const string Reset = "Reset";
}
