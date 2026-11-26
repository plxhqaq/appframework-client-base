// ============================================================================
//  文件：VirtualPositionAddressSettings.cs
//  说明：虚位测试模块 PLC 地址配置（按模块分区，配置驱动全量地址）。
//        每组地址按站号（1 起）建字典；缺省由 CheckAddress() 依旧程序工位偏移
//        规则补齐（D 区 = 基址 + (站号-1)*100，L 区报警位 = 基址 + 22528 + (站号-1)），
//        与 VirtualPositionPlcAddresses.CreateForStation 的公式逐字一致，保证默认现场行为等价。
//        现场可在此配置覆盖任一站点地址；VirtualPositionPlcAddresses/VirtualPositionPlcAddressTable
//        经 ConfigManager 读取本配置实现「配置驱动全量地址表」。
// ============================================================================

using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 虚位测试模块 PLC 地址配置。D 区交互/参数/命令地址与 L 区报警位地址逐组按站号维护。
    /// </summary>
    [ConfigFile("VirtualPositionAddressSettings")]
    public class VirtualPositionAddressSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>D 区工位偏移基数（与旧程序一致：D = (站号-1)*D_StationStride）</summary>
        private const int D_StationStride = 100;

        /// <summary>L 区报警位基址偏移（与旧程序一致：22528 + (站号-1)）</summary>
        private const int L_BaseOffset = 22528;

        /// <summary>支持的站点总数（默认布局补齐范围；现场更多工位可上调）</summary>
        public int WorkstationNumber { get; set; } = 24;

        // ---- 握手/状态交互标志（读写） ----
        /// <summary>采集标志地址（1 去程 / 2 回程 / 4 完成 / 0 停止 / 11 启动请求）</summary>
        public Dictionary<int, string> Address_CollectFlag { get; set; } = [];

        /// <summary>扫码校验标志地址（1 通过 / 5 失败）</summary>
        public Dictionary<int, string> Address_ScanFlag { get; set; } = [];

        /// <summary>测试进行标志地址</summary>
        public Dictionary<int, string> Address_TestEndFlag { get; set; } = [];

        /// <summary>变位触发标志地址</summary>
        public Dictionary<int, string> Address_PositionChangeFlag { get; set; } = [];

        /// <summary>提前回程标志地址（扭矩达上限）</summary>
        public Dictionary<int, string> Address_TestRunNegFlag { get; set; } = [];

        // ---- 模式/屏蔽切换标志（读写） ----
        /// <summary>自动模式切换标志地址</summary>
        public Dictionary<int, string> Address_AutoSwitch { get; set; } = [];

        /// <summary>光栅屏蔽切换标志地址</summary>
        public Dictionary<int, string> Address_GratingShielding { get; set; } = [];

        /// <summary>扫码屏蔽切换标志地址</summary>
        public Dictionary<int, string> Address_ScanShielding { get; set; } = [];

        // ---- 参数下发（只写，Float/Int） ----
        /// <summary>回程暂停时间设定地址</summary>
        public Dictionary<int, string> Address_TestBackPauseTime { get; set; } = [];

        /// <summary>测试等待时间设定地址</summary>
        public Dictionary<int, string> Address_TestWaitTime { get; set; } = [];

        /// <summary>变位次数设定地址</summary>
        public Dictionary<int, string> Address_SpaceTimes { get; set; } = [];

        /// <summary>测试起始位置设定地址</summary>
        public Dictionary<int, string> Address_TestStartPosition { get; set; } = [];

        /// <summary>测试结束位置设定地址</summary>
        public Dictionary<int, string> Address_TestEndPosition { get; set; } = [];

        /// <summary>变位目标位置设定地址</summary>
        public Dictionary<int, string> Address_PositionChangeSetPosition { get; set; } = [];

        /// <summary>零点设置地址（清零检查触发）</summary>
        public Dictionary<int, string> Address_ZeroPointSet { get; set; } = [];

        /// <summary>手动速度设定地址</summary>
        public Dictionary<int, string> Address_ManualSpeed { get; set; } = [];

        /// <summary>回程速度设定地址</summary>
        public Dictionary<int, string> Address_TestReturnSpeed { get; set; } = [];

        /// <summary>去程速度设定地址</summary>
        public Dictionary<int, string> Address_TestGoSpeed { get; set; } = [];

        /// <summary>空行程回程速度设定地址</summary>
        public Dictionary<int, string> Address_TestSpaceReturnSpeed { get; set; } = [];

        /// <summary>空行程去程速度设定地址</summary>
        public Dictionary<int, string> Address_TestSpaceGoSpeed { get; set; } = [];

        // ---- 命令位（只写） ----
        /// <summary>轴复位命令地址</summary>
        public Dictionary<int, string> Address_AxisReset { get; set; } = [];

        /// <summary>故障静音命令地址</summary>
        public Dictionary<int, string> Address_FaultSilencing { get; set; } = [];

        /// <summary>点动正转命令地址</summary>
        public Dictionary<int, string> Address_JogPos { get; set; } = [];

        /// <summary>点动反转命令地址</summary>
        public Dictionary<int, string> Address_JogNeg { get; set; } = [];

        // ---- 监视地址（只读） ----
        /// <summary>当前位置地址（浮点，只读）</summary>
        public Dictionary<int, string> Address_NowPosition { get; set; } = [];

        /// <summary>伺服报警位地址（L 区，只读）</summary>
        public Dictionary<int, string> Address_ServoAlarm { get; set; } = [];

        /// <summary>光栅屏蔽报警位地址（L 区，只读）</summary>
        public Dictionary<int, string> Address_GratingShieldingAlarm { get; set; } = [];

        /// <summary>回原点报警位地址（L 区，只读）</summary>
        public Dictionary<int, string> Address_BackToOriginAlarm { get; set; } = [];

        /// <summary>急停报警位地址（L 区，只读）</summary>
        public Dictionary<int, string> Address_EmergencyStopAlarm { get; set; } = [];

        /// <summary>物料未取出无法复位报警位地址（L 区，只读；回原时有料置位、取料后复位）</summary>
        public Dictionary<int, string> Address_MaterialNotRemovedAlarm { get; set; } = [];

        /// <summary>
        /// 取指定站点的地址；缺失/空则回退默认公式。
        /// </summary>
        /// <param name="group">地址分组字典</param>
        /// <param name="stationNumber">工位号（从 1 开始）</param>
        /// <param name="defaultAddress">默认公式算出的地址</param>
        public static string Resolve(Dictionary<int, string> group, int stationNumber, string defaultAddress)
        {
            if (group.TryGetValue(stationNumber, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
            return defaultAddress;
        }

        /// <summary>
        /// 幂等补齐默认布局（缺失或空值按旧程序工位偏移公式填充）。
        /// </summary>
        /// <returns>是否修改了内容</returns>
        public bool CheckAddress()
        {
            bool result = false;
            for (int i = 1; i <= WorkstationNumber; i++)
            {
                int d = (i - 1) * D_StationStride;   // D 区工位偏移
                int l = L_BaseOffset + (i - 1);      // L 区报警位偏移
                // 旧程序 ScanFlag 为硬编码特例：工位1=240、工位2=242、工位3及以上=236
                string scanFlag = i switch { 1 => "240", 2 => "242", _ => "236" };

                result |= Fill(Address_CollectFlag, i, $"{232 + d}");
                result |= Fill(Address_ScanFlag, i, scanFlag);
                result |= Fill(Address_TestEndFlag, i, $"{234 + d}");
                result |= Fill(Address_PositionChangeFlag, i, $"{270 + d}");
                result |= Fill(Address_TestRunNegFlag, i, $"{272 + d}");
                result |= Fill(Address_AutoSwitch, i, $"{220 + d}");
                result |= Fill(Address_GratingShielding, i, $"{230 + d}");
                result |= Fill(Address_ScanShielding, i, $"{250 + d}");
                result |= Fill(Address_TestBackPauseTime, i, $"{200 + d}");
                result |= Fill(Address_TestWaitTime, i, $"{210 + d}");
                result |= Fill(Address_SpaceTimes, i, $"{238 + d}");
                result |= Fill(Address_TestStartPosition, i, $"{1022 + d}");
                result |= Fill(Address_TestEndPosition, i, $"{1024 + d}");
                result |= Fill(Address_PositionChangeSetPosition, i, $"{1026 + d}");
                result |= Fill(Address_ZeroPointSet, i, $"{1020 + d}");
                result |= Fill(Address_ManualSpeed, i, $"{2050 + d}");
                result |= Fill(Address_TestReturnSpeed, i, $"{2060 + d}");
                result |= Fill(Address_TestGoSpeed, i, $"{2070 + d}");
                result |= Fill(Address_TestSpaceReturnSpeed, i, $"{2080 + d}");
                result |= Fill(Address_TestSpaceGoSpeed, i, $"{2090 + d}");
                result |= Fill(Address_AxisReset, i, $"{222 + d}");
                result |= Fill(Address_FaultSilencing, i, $"{224 + d}");
                result |= Fill(Address_JogPos, i, $"{226 + d}");
                result |= Fill(Address_JogNeg, i, $"{228 + d}");
                result |= Fill(Address_NowPosition, i, $"{2000 + d}");
                result |= Fill(Address_ServoAlarm, i, $"{501 + l}");
                result |= Fill(Address_GratingShieldingAlarm, i, $"{519 + l}");
                result |= Fill(Address_BackToOriginAlarm, i, $"{525 + l}");
                result |= Fill(Address_EmergencyStopAlarm, i, $"{531 + l}");
                // 物料未取出报警位：工位 1/2/3 = L128/L129/L130（与其余报警位同属「L 标号 + (站号-1)」布局）
                result |= Fill(Address_MaterialNotRemovedAlarm, i, $"{128 + l}");
            }
            return result;
        }

        /// <summary>缺失或空值时按默认公式填充并返回是否改动</summary>
        private static bool Fill(Dictionary<int, string> group, int station, string def)
        {
            if (!group.TryGetValue(station, out string? value) || string.IsNullOrEmpty(value))
            {
                group[station] = def;
                return true;
            }
            return false;
        }

        /// <summary>恢复默认值（清空全部覆盖并按默认布局重填）</summary>
        public void ResetToDefault()
        {
            Address_CollectFlag.Clear();
            Address_ScanFlag.Clear();
            Address_TestEndFlag.Clear();
            Address_PositionChangeFlag.Clear();
            Address_TestRunNegFlag.Clear();
            Address_AutoSwitch.Clear();
            Address_GratingShielding.Clear();
            Address_ScanShielding.Clear();
            Address_TestBackPauseTime.Clear();
            Address_TestWaitTime.Clear();
            Address_SpaceTimes.Clear();
            Address_TestStartPosition.Clear();
            Address_TestEndPosition.Clear();
            Address_PositionChangeSetPosition.Clear();
            Address_ZeroPointSet.Clear();
            Address_ManualSpeed.Clear();
            Address_TestReturnSpeed.Clear();
            Address_TestGoSpeed.Clear();
            Address_TestSpaceReturnSpeed.Clear();
            Address_TestSpaceGoSpeed.Clear();
            Address_AxisReset.Clear();
            Address_FaultSilencing.Clear();
            Address_JogPos.Clear();
            Address_JogNeg.Clear();
            Address_NowPosition.Clear();
            Address_ServoAlarm.Clear();
            Address_GratingShieldingAlarm.Clear();
            Address_BackToOriginAlarm.Clear();
            Address_EmergencyStopAlarm.Clear();
            Address_MaterialNotRemovedAlarm.Clear();
            CheckAddress();
        }
    }
}
