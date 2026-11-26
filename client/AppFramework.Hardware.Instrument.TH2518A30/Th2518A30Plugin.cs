// ============================================================================
//  文件：Th2518A30Plugin.cs
//  说明：TH2518A-30 TCP SCPI 仪器插件描述符。声明 IP、端口及连接/响应超时，
//        运行时按 InstrumentInstanceConfig 创建设备并保存只读配置快照。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2518A30;

/// <summary>TH2518A-30 仪器插件描述符（静态单例，App 层插件清单挂接用）。</summary>
public sealed class Th2518A30Plugin : IInstrumentPluginDescriptor
{
    public static Th2518A30Plugin Instance { get; } = new();
    private Th2518A30Plugin() { }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.TH2518A30;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginTh2518A30";

    /// <inheritdoc />
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new() { Key = "IpAddress", DisplayNameKey = "HSW_Th2518Ip", DefaultValue = "192.168.1.210" },
        new() { Key = "TcpPort", DisplayNameKey = "HSW_Th2518TcpPort", Kind = PropertyEditorKind.Integer, DefaultValue = "8000", Min = 1, Max = 65535 },
        new() { Key = "ConnectTimeoutMs", DisplayNameKey = "HSW_ConnectTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "3000", Min = 100, Max = 60000 },
        new() { Key = "ResponseTimeoutMs", DisplayNameKey = "HSW_ReceiveTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "30000", Min = 100, Max = 120000 }
    ];

    /// <inheritdoc />
    public IInstrumentDevice CreateInstrument(IServiceProvider services, InstrumentInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        Th2518A30ConnectionOptions options = new()
        {
            IpAddress = InstrumentConfigReader.GetString(ConnectionProperties, config, "IpAddress"),
            TcpPort = InstrumentConfigReader.GetInt(ConnectionProperties, config, "TcpPort"),
            ConnectTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ConnectTimeoutMs"),
            ResponseTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ResponseTimeoutMs")
        };
        Th2518A30Device device = new(config.Name, options);
        device.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));
        return device;
    }
}
