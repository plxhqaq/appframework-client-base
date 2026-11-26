// ============================================================================
//  文件：VirtualPositionPlcAddresses.cs
//  说明：虚位测试单工位 PLC 地址表（配置驱动）。
//        默认地址依旧程序工位偏移规则（D = (站号-1)*100、L = 22528 + (站号-1)），
//        并可经 VirtualPositionAddressSettings 逐站覆盖（经 ConfigManager 读取），
//        使现场改配置即改地址、无需改代码——对应 WS4「配置驱动全量地址」。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;

namespace AppFramework.Module.VirtualPosition.Models;

/// <summary>
/// 单工位虚位测试 PLC 地址表。地址格式为 HSL Modbus 风格数字字符串（如 "232"）。
/// </summary>
public sealed class VirtualPositionPlcAddresses
{
    /// <summary>回程暂停时间设定（D 区）</summary>
    public string TestBackPauseTimeAddr { get; set; } = string.Empty;

    /// <summary>测试等待时间设定（D 区）</summary>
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

    /// <summary>采集标志：1 去程 / 2 回程 / 4 完成 / 0/5 停止（核心轮询地址）</summary>
    public string CollectFlagAddr { get; set; } = string.Empty;

    /// <summary>扫码成功标志：校验通过置 1、失败置 5</summary>
    public string ScanFlagAddr { get; set; } = string.Empty;

    /// <summary>测试结束标志：1=测试进行中</summary>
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

    /// <summary>伺服报警位（L 区）</summary>
    public string ServoAlarmAddr { get; set; } = string.Empty;

    /// <summary>光栅屏蔽报警位（L 区）</summary>
    public string GratingShieldingAlarmAddr { get; set; } = string.Empty;

    /// <summary>回原点报警位（L 区）</summary>
    public string BackToOriginAlarmAddr { get; set; } = string.Empty;

    /// <summary>急停报警位（L 区）</summary>
    public string EmergencyStopAlarmAddr { get; set; } = string.Empty;

    /// <summary>物料未取出无法复位报警位（L 区：回原时有料即置位，取走料后复位）</summary>
    public string MaterialNotRemovedAlarmAddr { get; set; } = string.Empty;

    /// <summary>
    /// 按工位号生成地址表：优先取 <see cref="VirtualPositionAddressSettings"/> 的逐站配置，
    /// 缺失/空回退默认偏移公式（与旧程序逐字一致）。
    /// </summary>
    /// <param name="stationNumber">工位号（从 1 开始）</param>
    public static VirtualPositionPlcAddresses CreateForStation(int stationNumber)
    {
        if (stationNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stationNumber), LanguageManager.Instance["EXC_StationNumRange"]);
        }

        int d = (stationNumber - 1) * 100;   // D 区工位偏移
        int l = 22528 + (stationNumber - 1); // L 区报警位偏移
        // 旧程序 ScanFlag 为硬编码特例：工位1=240、工位2=242、工位3及以上恒 236（不随 D 区偏移）
        string scanDefault = stationNumber switch { 1 => "240", 2 => "242", _ => "236" };

        // 读取配置（缺失时以默认公式作为回退；配置读取异常同样回退，绝不因配置缺失阻断工位创建）
        VirtualPositionAddressSettings s;
        try
        {
            s = ConfigManager.Instance.Get<VirtualPositionAddressSettings>();
        }
        catch
        {
            s = new VirtualPositionAddressSettings();
        }

        string R(Dictionary<int, string> g, string def) => VirtualPositionAddressSettings.Resolve(g, stationNumber, def);

        return new VirtualPositionPlcAddresses
        {
            TestBackPauseTimeAddr = R(s.Address_TestBackPauseTime, $"{200 + d}"),
            TestWaitTimeAddr = R(s.Address_TestWaitTime, $"{210 + d}"),
            AutoSwitchAddr = R(s.Address_AutoSwitch, $"{220 + d}"),
            AxisResetAddr = R(s.Address_AxisReset, $"{222 + d}"),
            FaultSilencingAddr = R(s.Address_FaultSilencing, $"{224 + d}"),
            JogPosAddr = R(s.Address_JogPos, $"{226 + d}"),
            JogNegAddr = R(s.Address_JogNeg, $"{228 + d}"),
            GratingShieldingAddr = R(s.Address_GratingShielding, $"{230 + d}"),
            ScanShieldingAddr = R(s.Address_ScanShielding, $"{250 + d}"),
            CollectFlagAddr = R(s.Address_CollectFlag, $"{232 + d}"),
            ScanFlagAddr = R(s.Address_ScanFlag, scanDefault),
            TestEndFlagAddr = R(s.Address_TestEndFlag, $"{234 + d}"),
            SpaceTimesAddr = R(s.Address_SpaceTimes, $"{238 + d}"),
            PositionChangeFlagAddr = R(s.Address_PositionChangeFlag, $"{270 + d}"),
            TestRunNegFlagAddr = R(s.Address_TestRunNegFlag, $"{272 + d}"),
            ZeroPointSetAddr = R(s.Address_ZeroPointSet, $"{1020 + d}"),
            TestStartPositionAddr = R(s.Address_TestStartPosition, $"{1022 + d}"),
            TestEndPositionAddr = R(s.Address_TestEndPosition, $"{1024 + d}"),
            PositionChangeSetPositionAddr = R(s.Address_PositionChangeSetPosition, $"{1026 + d}"),
            NowPositionAddr = R(s.Address_NowPosition, $"{2000 + d}"),
            ManualSpeedAddr = R(s.Address_ManualSpeed, $"{2050 + d}"),
            TestReturnSpeedAddr = R(s.Address_TestReturnSpeed, $"{2060 + d}"),
            TestGoSpeedAddr = R(s.Address_TestGoSpeed, $"{2070 + d}"),
            TestSpaceReturnSpeedAddr = R(s.Address_TestSpaceReturnSpeed, $"{2080 + d}"),
            TestSpaceGoSpeedAddr = R(s.Address_TestSpaceGoSpeed, $"{2090 + d}"),
            ServoAlarmAddr = R(s.Address_ServoAlarm, $"{501 + l}"),
            GratingShieldingAlarmAddr = R(s.Address_GratingShieldingAlarm, $"{519 + l}"),
            BackToOriginAlarmAddr = R(s.Address_BackToOriginAlarm, $"{525 + l}"),
            EmergencyStopAlarmAddr = R(s.Address_EmergencyStopAlarm, $"{531 + l}"),
            // 工位 1/2/3 = L128/L129/L130（与扭力测试同一 L 区布局规则），可经配置逐站覆盖
            MaterialNotRemovedAlarmAddr = R(s.Address_MaterialNotRemovedAlarm, $"{128 + l}"),
        };
    }
}
