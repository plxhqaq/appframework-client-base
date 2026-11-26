// ============================================================================
//  文件：TorqueTestPlcAddresses.cs
//  说明：扭力测试工位 PLC 地址表。
//        默认地址按旧程序（PLCUtils.InitAddress）的工位偏移规则生成：
//        D 区基址 + (工位号-1)*100，L 区报警位基址 + 22528 + (工位号-1)。
//        所有不满足默认布局的现场可通过属性覆盖。
// ============================================================================

using AppFramework.Core.Internationalization;

namespace AppFramework.Module.TorqueTest.Models;

/// <summary>
/// 单工位扭力测试 PLC 地址表。
/// 地址格式为 HSL Modbus 风格的数字字符串（如 "232"）。
/// </summary>
public sealed class TorqueTestPlcAddresses
{
    /// <summary>回程暂停时间设定（D区）</summary>
    public string TestBackPauseTimeAddr { get; set; } = string.Empty;

    /// <summary>测试等待时间设定（D区）</summary>
    public string TestWaitTimeAddr { get; set; } = string.Empty;

    /// <summary>自动切换标志</summary>
    public string AutoSwitchAddr { get; set; } = string.Empty;

    /// <summary>轴复位标志</summary>
    public string AxisResetAddr { get; set; } = string.Empty;

    /// <summary>故障静音标志</summary>
    public string FaultSilencingAddr { get; set; } = string.Empty;

    /// <summary>点动正转</summary>
    public string JogPosAddr { get; set; } = string.Empty;

    /// <summary>点动反转</summary>
    public string JogNegAddr { get; set; } = string.Empty;

    /// <summary>光栅屏蔽标志</summary>
    public string GratingShieldingAddr { get; set; } = string.Empty;

    /// <summary>扫码屏蔽标志</summary>
    public string ScanShieldingAddr { get; set; } = string.Empty;

    /// <summary>采集标志：1=去程 2=回程 4=完成 0/5=停止（核心轮询地址）</summary>
    public string CollectFlagAddr { get; set; } = string.Empty;

    /// <summary>扫码成功标志：校验通过置 1、失败置 5（旧程序 ScanFlag）</summary>
    public string ScanFlagAddr { get; set; } = string.Empty;

    /// <summary>测试结束标志：1=测试进行中（去程开始时置位）</summary>
    public string TestEndFlagAddr { get; set; } = string.Empty;

    /// <summary>变位次数设定</summary>
    public string SpaceTimesAddr { get; set; } = string.Empty;

    /// <summary>变位触发标志</summary>
    public string PositionChangeFlagAddr { get; set; } = string.Empty;

    /// <summary>提前回程标志：扭矩达上限时置 1 通知 PLC 提前反向</summary>
    public string TestRunNegFlagAddr { get; set; } = string.Empty;

    /// <summary>零点设置标志（清零检查状态触发）</summary>
    public string ZeroPointSetAddr { get; set; } = string.Empty;

    /// <summary>测试起始位置</summary>
    public string TestStartPositionAddr { get; set; } = string.Empty;

    /// <summary>测试结束位置</summary>
    public string TestEndPositionAddr { get; set; } = string.Empty;

    /// <summary>变位目标位置设定</summary>
    public string PositionChangeSetPositionAddr { get; set; } = string.Empty;

    /// <summary>当前位置（浮点）</summary>
    public string NowPositionAddr { get; set; } = string.Empty;

    /// <summary>手动速度</summary>
    public string ManualSpeedAddr { get; set; } = string.Empty;

    /// <summary>回程速度</summary>
    public string TestReturnSpeedAddr { get; set; } = string.Empty;

    /// <summary>去程速度</summary>
    public string TestGoSpeedAddr { get; set; } = string.Empty;

    /// <summary>空行程回程速度</summary>
    public string TestSpaceReturnSpeedAddr { get; set; } = string.Empty;

    /// <summary>空行程去程速度</summary>
    public string TestSpaceGoSpeedAddr { get; set; } = string.Empty;

    /// <summary>伺服报警位（L区）</summary>
    public string ServoAlarmAddr { get; set; } = string.Empty;

    /// <summary>光栅屏蔽报警位（L区）</summary>
    public string GratingShieldingAlarmAddr { get; set; } = string.Empty;

    /// <summary>回原点报警位（L区）</summary>
    public string BackToOriginAlarmAddr { get; set; } = string.Empty;

    /// <summary>急停报警位（L区）</summary>
    public string EmergencyStopAlarmAddr { get; set; } = string.Empty;

    /// <summary>物料未取出无法复位报警位（L区：回原时有料即置位，取走料后复位）</summary>
    public string MaterialNotRemovedAlarmAddr { get; set; } = string.Empty;

    /// <summary>
    /// 按旧程序的工位偏移规则生成默认地址表。
    /// D 区偏移 = (工位号-1)*100；L 区报警位偏移 = 22528 + (工位号-1)。
    /// </summary>
    /// <param name="stationNumber">工位号（从 1 开始）</param>
    public static TorqueTestPlcAddresses CreateForStation(int stationNumber)
    {
        if (stationNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stationNumber), LanguageManager.Instance["EXC_StationNumRange"]);
        }

        int d = (stationNumber - 1) * 100;   // D 区工位偏移
        int l = 22528 + (stationNumber - 1); // L 区报警位偏移

        // 旧程序 ScanFlag 为硬编码特例：工位1=240、工位2=242、工位3及以上=236
        string scanFlag = stationNumber switch { 1 => "240", 2 => "242", _ => "236" };

        return new TorqueTestPlcAddresses
        {
            TestBackPauseTimeAddr = $"{200 + d}",
            TestWaitTimeAddr = $"{210 + d}",
            AutoSwitchAddr = $"{220 + d}",
            AxisResetAddr = $"{222 + d}",
            FaultSilencingAddr = $"{224 + d}",
            JogPosAddr = $"{226 + d}",
            JogNegAddr = $"{228 + d}",
            GratingShieldingAddr = $"{230 + d}",
            ScanShieldingAddr = $"{250 + d}",
            CollectFlagAddr = $"{232 + d}",
            ScanFlagAddr = scanFlag,
            TestEndFlagAddr = $"{234 + d}",
            SpaceTimesAddr = $"{238 + d}",
            PositionChangeFlagAddr = $"{270 + d}",
            TestRunNegFlagAddr = $"{272 + d}",
            ZeroPointSetAddr = $"{1020 + d}",
            TestStartPositionAddr = $"{1022 + d}",
            TestEndPositionAddr = $"{1024 + d}",
            PositionChangeSetPositionAddr = $"{1026 + d}",
            NowPositionAddr = $"{2000 + d}",
            ManualSpeedAddr = $"{2050 + d}",
            TestReturnSpeedAddr = $"{2060 + d}",
            TestGoSpeedAddr = $"{2070 + d}",
            TestSpaceReturnSpeedAddr = $"{2080 + d}",
            TestSpaceGoSpeedAddr = $"{2090 + d}",
            ServoAlarmAddr = $"{501 + l}",
            GratingShieldingAlarmAddr = $"{519 + l}",
            BackToOriginAlarmAddr = $"{525 + l}",
            EmergencyStopAlarmAddr = $"{531 + l}",
            // 物料未取出报警位：工位 1/2/3 = L128/L129/L130，与其余报警位同属「L 标号 + (工位号-1)」布局
            MaterialNotRemovedAlarmAddr = $"{128 + l}"
        };
    }
}
