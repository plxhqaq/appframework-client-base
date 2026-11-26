// ============================================================================
//  文件：Fy072CollectorPlugin.cs
//  说明：FY072 采集盒插件描述符。声明连接参数元数据（本地/设备 IP 端口）
//        与数据通道（Encoder/Weight）；装配阶段注册类型级基础设施（通道数据源），
//        运行时工厂按配置创建采集器实例（含数据管道组装）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.FY072.Models;
using AppFramework.Hardware.DataAcquisition.Manager;
using AppFramework.Hardware.DataAcquisition.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Hardware.DataAcquisition.FY072.Plugins;

/// <summary>
/// FY072 采集盒插件描述符（静态单例，App 层插件数组挂接用）。
/// </summary>
public sealed class Fy072CollectorPlugin : ICollectorPluginDescriptor
{
    /// <summary>插件单例（App 层插件数组挂接用）</summary>
    public static Fy072CollectorPlugin Instance { get; } = new();

    private Fy072CollectorPlugin()
    {
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.Fy072;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginFy072";

    /// <inheritdoc />
    public IReadOnlyList<ChannelDescriptor> Channels { get; } =
    [
        new ChannelDescriptor { Id = Fy072Channels.Encoder, DisplayNameKey = "HSW_ChannelEncoder", DefaultUnit = "mm", Quantity = ChannelQuantity.Encoder },
        new ChannelDescriptor { Id = Fy072Channels.Weight, DisplayNameKey = "HSW_ChannelWeight", DefaultUnit = "N.mm", Quantity = ChannelQuantity.Analog }
    ];

    /// <inheritdoc />
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new ConnectionPropertyDescriptor
        {
            Key = "LocalIp",
            DisplayNameKey = "HSW_LocalIp",
            DefaultValue = "192.168.0.1"
        },
        new ConnectionPropertyDescriptor
        {
            Key = "LocalPort",
            DisplayNameKey = "HSW_LocalPort",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "9000",
            Min = 1,
            Max = 65535
        },
        new ConnectionPropertyDescriptor
        {
            Key = "DeviceIp",
            DisplayNameKey = "HSW_DeviceIp",
            DefaultValue = "192.168.0.2"
        },
        new ConnectionPropertyDescriptor
        {
            Key = "DevicePort",
            DisplayNameKey = "HSW_DevicePort",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "9000",
            Min = 1,
            Max = 65535
        }
    ];

    /// <inheritdoc />
    public void RegisterInfrastructure(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 通用换算层策略：RealtimeDataFrame 封闭注册解析优先于框架开放泛型兜底（NullScalingLayer）
        services.TryAddSingleton<IScalingLayer<RealtimeDataFrame>, RealtimeFrameScalingLayer>();

        // 通道数据源（多实现集合服务：每个插件各自贡献一个，由 IEnumerable 聚合；
        // 必须用 AddSingleton 而非 TryAdd，否则同名服务仅首个注册的插件存活、其余被静默丢弃）
        services.AddSingleton<ICollectorChannelSource, Fy072ChannelSource>();

        // 原始值快照源（同上：多实现集合，按 TypeId 区分）
        services.AddSingleton<IRawCollectorSnapshotSource, Fy072RawSnapshotSource>();
    }

    /// <inheritdoc />
    public IDataCollector CreateCollector(IServiceProvider services, CollectorConfig config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        var options = new Fy072UdpOptions
        {
            Name = config.Name,
            LocalIp = GetString(config, "LocalIp"),
            LocalPort = GetInt(config, "LocalPort"),
            DeviceIp = GetString(config, "DeviceIp"),
            DevicePort = GetInt(config, "DevicePort")
        };

        var collector = new Fy072UdpCollector(options);

        // 组装数据管道：采集器 → 直通适配器 → 事件总线（构造时自动注入发布处理器）
        _ = new CollectorAdapterPipeline<RealtimeDataFrame, RealtimeDataFrame>(
            collector,
            new PassThroughAdapter<RealtimeDataFrame>(),
            services.GetRequiredService<IDataEventBus<RealtimeDataFrame>>(),
            services.GetRequiredService<IScalingLayer<RealtimeDataFrame>>());

        // 只读配置快照（设备主页配置参数区展示）
        collector.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

        return collector;
    }

    /// <summary>按描述符读取字符串参数（缺失/空白回退默认值）</summary>
    private string GetString(CollectorConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = ConnectionProperties.First(p => p.Key == key);
        return config.Settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : descriptor.DefaultValue;
    }

    /// <summary>按描述符读取整型参数（缺失/非法回退默认值）</summary>
    private int GetInt(CollectorConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = ConnectionProperties.First(p => p.Key == key);
        return config.Settings.TryGetValue(key, out string? value) && int.TryParse(value, out int parsed)
            ? parsed
            : int.Parse(descriptor.DefaultValue);
    }
}
