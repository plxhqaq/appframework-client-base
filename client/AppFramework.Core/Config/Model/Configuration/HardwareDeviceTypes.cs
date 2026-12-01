
namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 硬件设备类型标识常量（配置 TypeId 与插件描述符 TypeId 的匹配键）。
    /// 新增设备类型时在此追加常量，并在 App 层插件数组挂接对应描述符。
    /// </summary>
    public static class HardwareDeviceTypes
    {
        /// <summary>FY072 采集盒（UDP 双通道采集器）</summary>
        public const string Fy072 = "FY072";

        /// <summary>C2A4 采集卡（EtherCAT 模拟量+编码器采集器，多网口初始化）</summary>
        public const string C2A4 = "C2A4";

        /// <summary>Modbus-TCP PLC 连接</summary>
        public const string ModbusTcp = "ModbusTcp";

        /// <summary>Modbus-RTU PLC 连接（RS485 串口）</summary>
        public const string ModbusRtu = "ModbusRtu";

        /// <summary>串口扫码枪</summary>
        public const string ScanSerial = "ScanSerial";

        /// <summary>网口扫码枪（本机作为客户端连接扫码枪）</summary>
        public const string ScanEthernetClient = "ScanEthernetClient";

        /// <summary>网口扫码枪（本机作为服务器监听扫码枪连接）</summary>
        public const string ScanEthernetServer = "ScanEthernetServer";

        /// <summary>USB 扫码枪（键盘仿真）</summary>
        public const string ScanUsb = "ScanUsb";

        /// <summary>TH9110 绝缘耐压测试仪（RS232 串口 / 串口转网口透传）</summary>
        public const string TH9110 = "TH9110";

        /// <summary>信捷 HPF 伺服专机（伺服压机，经 Modbus-RTU 串口通讯）</summary>
        public const string XinjeHpfServoPress = "XinjeHpfServoPress";

        /// <summary>基恩士 MC 协议 PLC（QnA 兼容 3E 帧，TCP）</summary>
        public const string KeyenceMc = "KeyenceMc";

        /// <summary>同惠 TH2518A-30 直流电阻测试仪（TCP SCPI）</summary>
        public const string TH2518A30 = "TH2518A30";

        /// <summary>Keithley 2602 源表（RS-232 TSP）</summary>
        public const string Keithley2602 = "Keithley2602";

        /// <summary>同惠 TH2690 高阻绝缘电阻测试仪（RS232 / 仪器原生 LAN，SCPI）</summary>
        public const string TH2690 = "TH2690";

        /// <summary>通用串口 SCPI/命令式 LCR（型号命令由测试档案配置）</summary>
        public const string LcrSerial = "LcrSerial";

        /// <summary>ADB 安卓设备</summary>
        public const string AdbAndroid = "AdbAndroid";
    }
}
