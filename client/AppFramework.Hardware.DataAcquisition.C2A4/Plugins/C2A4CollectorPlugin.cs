// ============================================================================
//  文件：C2A4CollectorPlugin.cs
//  说明：C2A4 采集卡插件描述符（静态单例，App 层插件数组挂接用）。
//        一张物理卡 = 一个 CollectorConfig = 6 通道（Analog0..3 / Encoder0..1）+ 网口 + 从站号 + 卡采样率。
//        声明连接参数元数据（网口下拉 Choice / 从站号 1-65535 / 采样率 1-30000）与数据通道；
//        装配阶段注册类型级基础设施（跨卡总线协调器 / 共享总线管理器 / 换算层 / 通道数据源 /
//        原始快照源）；运行时工厂按配置创建采集器实例（含管道组装）。
//        卡侧仅做满量程直出换算，通道级系数/补偿交由框架换算服务，故连接参数不含系数/补偿/单通道。
// ============================================================================

using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Manager;
using AppFramework.Hardware.DataAcquisition.C2A4.Models;
using AppFramework.Hardware.DataAcquisition.Manager;
using AppFramework.Hardware.DataAcquisition.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Hardware.DataAcquisition.C2A4.Plugins;

/// <summary>
/// C2A4 采集卡插件描述符。
/// </summary>
public sealed class C2A4CollectorPlugin : ICollectorPluginDescriptor
{
    /// <summary>插件单例（App 层插件数组挂接用）</summary>
    public static C2A4CollectorPlugin Instance { get; } = new();

    private C2A4CollectorPlugin()
    {
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.C2A4;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginC2A4";

    /// <inheritdoc />
    public IReadOnlyList<ChannelDescriptor> Channels { get; } =
    [
        new ChannelDescriptor { Id = C2A4Channels.Analog0, DisplayNameKey = "HSW_ChannelAnalog0", DefaultUnit = "N.mm", Quantity = ChannelQuantity.Analog },
        new ChannelDescriptor { Id = C2A4Channels.Analog1, DisplayNameKey = "HSW_ChannelAnalog1", DefaultUnit = "N.mm", Quantity = ChannelQuantity.Analog },
        new ChannelDescriptor { Id = C2A4Channels.Analog2, DisplayNameKey = "HSW_ChannelAnalog2", DefaultUnit = "N.mm", Quantity = ChannelQuantity.Analog },
        new ChannelDescriptor { Id = C2A4Channels.Analog3, DisplayNameKey = "HSW_ChannelAnalog3", DefaultUnit = "N.mm", Quantity = ChannelQuantity.Analog },
        new ChannelDescriptor { Id = C2A4Channels.Encoder0, DisplayNameKey = "HSW_ChannelEncoder0", DefaultUnit = "mm", Quantity = ChannelQuantity.Encoder },
        new ChannelDescriptor { Id = C2A4Channels.Encoder1, DisplayNameKey = "HSW_ChannelEncoder1", DefaultUnit = "mm", Quantity = ChannelQuantity.Encoder }
    ];

    /// <inheritdoc />
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new ConnectionPropertyDescriptor
        {
            Key = "NetworkPorts",
            DisplayNameKey = "HSW_C2A4NetworkPorts",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = string.Empty,
            ChoicesProvider = EnumerateNetworkPortChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "SlaveId",
            DisplayNameKey = "HSW_C2A4SlaveId",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "1",
            Min = 1,
            Max = 65535
        },
        new ConnectionPropertyDescriptor
        {
            Key = "SampleRateHz",
            DisplayNameKey = "HSW_C2A4SampleRate",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "1000",
            Min = 1,
            Max = 30000
        }
    ];

    /// <inheritdoc />
    public void RegisterInfrastructure(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 跨卡总线协调器（进程级单例）：统一初始化/启动/重启全部 C2A4 卡（总线协议必须一起启动）
        services.TryAddSingleton<ICollectorBusCoordinator, C2A4BusCoordinator>();

        // 共享 EtherCAT 总线管理器（进程级单例，跨采集器实例协调全局初始化）
        services.TryAddSingleton(C2A4BusManager.Instance);

        // 通用换算层策略：C2A4DataFrame 封闭注册优先于框架开放泛型兜底（NullScalingLayer）
        services.TryAddSingleton<IScalingLayer<C2A4DataFrame>, C2A4ScalingLayer>();

        // 通道数据源（多实现集合服务：每个插件各自贡献一个，由 IEnumerable 聚合；
        // 必须用 AddSingleton 而非 TryAdd，否则同名服务仅首个注册的插件存活、其余被静默丢弃）
        services.AddSingleton<ICollectorChannelSource, C2A4ChannelSource>();

        // 原始值快照源（同上：多实现集合，按 TypeId 区分）
        services.AddSingleton<IRawCollectorSnapshotSource, C2A4RawSnapshotSource>();
    }

    /// <inheritdoc />
    public IDataCollector CreateCollector(IServiceProvider services, CollectorConfig config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        var options = new C2A4Options
        {
            Name = config.Name,
            NetworkPorts = GetString(config, "NetworkPorts"),
            SlaveId = GetInt(config, "SlaveId"),
            SampleRateHz = GetInt(config, "SampleRateHz")
        };

        var collector = new C2A4Collector(options, services.GetRequiredService<ICollectorBusCoordinator>());

        // 组装数据管道：采集器 → 直通适配器 → 事件总线（构造时自动注入发布处理器）
        _ = new CollectorAdapterPipeline<C2A4DataFrame, C2A4DataFrame>(
            collector,
            new PassThroughAdapter<C2A4DataFrame>(),
            services.GetRequiredService<IDataEventBus<C2A4DataFrame>>(),
            services.GetRequiredService<IScalingLayer<C2A4DataFrame>>());

        // 只读配置快照（设备主页配置参数区展示）
        collector.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

        return collector;
    }

    /// <summary>
    /// 枚举可选网卡（取当前系统中存在的有线物理网卡：NetworkInterfaceType.Ethernet；已连线(Up)与网线被拔出(Down)的都保留，
    /// 仅排除设备已不在系统中的 NotPresent；排除回环/无线/蓝牙/虚拟隧道(Hyper-V·VMware·vEthernet·TAP·WAN Miniport·Npcap·Wintun 等)，
    /// 尤其排除同一本地连接上多出的 WFP(Windows 筛选平台)与 QoS(数据包调度程序)伪网卡。
    /// Value = Description；Display = "Name - IPv4 - Description"）。纯 BCL 实现（无 WPF 依赖），供设置页 Choice 惰性求值。
    /// </summary>
    private static IReadOnlyList<ChoiceOption> EnumerateNetworkPortChoices()
    {
        var options = new List<ChoiceOption>();
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return options;
        }

        // 采集卡走 EtherCAT 专口，只需有线以太网物理网卡；WFP/QoS 分组调度、虚拟/隧道/蓝牙等过滤型伪网卡
        // 会让"一个本地连接"冒出多个混淆选项，故按类型 + 关键字 + 存在性过滤剔除它们。
        foreach (NetworkInterface nic in interfaces)
        {
            // 仅有线以太网：一次性排除 Loopback / Wireless80211 / Tunnel / Unknown 等类型
            if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet)
            {
                continue;
            }

            // 存在即列出：已连线(Up) 与 启用但网线被拔出(Down) 的网卡都要——配置时不一定插着网线，
            // 不能用 Up 过滤（否则拔线状态下无可选项）；仅排除设备已不在系统中的 NotPresent。
            if (nic.OperationalStatus == OperationalStatus.NotPresent)
            {
                continue;
            }

            string description = nic.Description ?? string.Empty;
            string name = nic.Name ?? string.Empty;
            if (IsVirtualOrExcludedNic(name) || IsVirtualOrExcludedNic(description))
            {
                continue;
            }

            // 空 Description 无法被 Mb_SelectNetCardsByString 匹配，跳过。
            if (string.IsNullOrEmpty(description))
            {
                continue;
            }

            string ipv4 = GetFirstIPv4(nic);
            string display = string.Join(" - ",
                [name, string.IsNullOrEmpty(ipv4) ? "--" : ipv4, description]);

            options.Add(new ChoiceOption(description, display));
        }

        return options;
    }

    /// <summary>需排除的伪网卡关键字：WFP/QoS 分组调度、虚拟/隧道/回环/蓝牙等（匹配 Name 或 Description，兼容中英文系统）。</summary>
    private static readonly string[] VirtualNicKeywords =
    [
        "WFP", "QoS", "Packet Scheduler", "数据包调度",
        "Loopback", "Virtual", "VMware", "Hyper-V", "vEthernet", "TAP", "Tunnel", "ISATAP", "Teredo",
        "WAN Miniport", "Miniport", "Npcap", "Wintun", "PANGP", "Pseudo", "Bluetooth", "蓝牙", "伪", "隧道"
    ];

    /// <summary>判断给定网卡名/描述是否命中虚拟/隧道/回环/蓝牙关键字。</summary>
    private static bool IsVirtualOrExcludedNic(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (string keyword in VirtualNicKeywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>取该网卡的首个 IPv4 单播地址（无则空串）。</summary>
    private static string GetFirstIPv4(NetworkInterface nic)
    {
        try
        {
            foreach (UnicastIPAddressInformation ip in nic.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return ip.Address.ToString();
                }
            }
        }
        catch
        {
            // 枚举失败：按无地址处理
        }

        return string.Empty;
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
            : int.Parse(descriptor.DefaultValue, CultureInfo.InvariantCulture);
    }
}
