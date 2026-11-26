// ============================================================================
//  文件：SerialScanPlugin.cs
//  说明：串口扫码枪插件描述符。声明连接参数元数据（串口名/波特率/数据位/
//        停止位/校验位），运行时工厂按配置创建 SerialScanClient。
// ============================================================================

using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Hardware.Scan.Plugins;

namespace AppFramework.Hardware.Scan.Serial.Plugins
{
    /// <summary>
    /// 串口扫码枪插件描述符（静态单例，App 层插件清单挂接用）。
    /// </summary>
    public sealed class SerialScanPlugin : IScanPluginDescriptor
    {
        /// <summary>插件单例（App 层插件清单挂接用）</summary>
        public static SerialScanPlugin Instance { get; } = new();

        private SerialScanPlugin()
        {
        }

        /// <inheritdoc />
        public string TypeId => HardwareDeviceTypes.ScanSerial;

        /// <inheritdoc />
        public string DisplayNameKey => "HSW_ScanPluginSerial";

        /// <summary>串口枪可直接向设备发送触发指令，支持自动扫码</summary>
        public bool SupportsAutoScan => true;

        /// <inheritdoc />
        public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
        [
            new ConnectionPropertyDescriptor
            {
                Key = "PortName",
                DisplayNameKey = "CSV_ScannerCOM",
                DefaultValue = "COM1"
            },
            new ConnectionPropertyDescriptor
            {
                Key = "BaudRate",
                DisplayNameKey = "CSV_ScannerBaudrate",
                Kind = PropertyEditorKind.Integer,
                DefaultValue = "9600",
                Min = 1,
                Max = 921600
            },
            new ConnectionPropertyDescriptor
            {
                Key = "DataBits",
                DisplayNameKey = "CSV_ScannerDataBits",
                Kind = PropertyEditorKind.Integer,
                DefaultValue = "8",
                Min = 5,
                Max = 8
            },
            new ConnectionPropertyDescriptor
            {
                Key = "StopBits",
                DisplayNameKey = "CSV_ScannerStopBits",
                DefaultValue = "One"
            },
            new ConnectionPropertyDescriptor
            {
                Key = "Parity",
                DisplayNameKey = "CSV_ScannerParity",
                DefaultValue = "None"
            }
        ];

        /// <inheritdoc />
        public IScanClient CreateScanner(IServiceProvider services, ScanInstanceConfig config)
        {
            ArgumentNullException.ThrowIfNull(config);

            var client = new SerialScanClient(
                config.Name,
                ScanConfigReader.GetString(ConnectionProperties, config, "PortName"),
                ScanConfigReader.GetInt(ConnectionProperties, config, "BaudRate"),
                ScanConfigReader.GetInt(ConnectionProperties, config, "DataBits"),
                ParseStopBits(ScanConfigReader.GetString(ConnectionProperties, config, "StopBits")),
                ParseParity(ScanConfigReader.GetString(ConnectionProperties, config, "Parity")));

            // 只读配置快照（设备主页配置参数区展示）
            client.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

            return client;
        }

        /// <summary>解析停止位文本（非法回退 One）</summary>
        private static StopBits ParseStopBits(string value) =>
            Enum.TryParse(value, ignoreCase: true, out StopBits parsed) ? parsed : StopBits.One;

        /// <summary>解析校验位文本（非法回退 None）</summary>
        private static Parity ParseParity(string value) =>
            Enum.TryParse(value, ignoreCase: true, out Parity parsed) ? parsed : Parity.None;
    }
}
