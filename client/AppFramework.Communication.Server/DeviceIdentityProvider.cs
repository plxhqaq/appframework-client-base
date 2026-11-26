using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using Platform.Contracts.Devices;

namespace AppFramework.Communication.Server;

/// <summary>
/// 设备身份提供者（ST-11）：同时采集 SMBIOS UUID 与系统盘物理硬盘序列号，持久化
/// <c>InstallGuid</c>、框架版本号，交由平台 <see cref="DeviceIdentityHasher"/> 计算机器码与安装指纹。
/// <para>
/// 平台按 SMBIOS UUID → 系统盘序列号择优；两者都取不到时<strong>不生成机器码</strong>，
/// 注册与授权登录都会失败并提示联系管理员，避免每次重装都变成新节点。
/// </para>
/// <para>
/// 设备名分两层：<see cref="AutoName"/>（机器名）负责唯一性与可追溯，<see cref="CustomName"/>
/// （连接设置里的自定义名）随注册上报；平台管理端改过名后以管理端为准。
/// </para>
/// </summary>
/// <remarks>
/// 持久化文件 <c>ClientIdentity.json</c> 落在 <see cref="ConfigManager"/> 的 BaseDirectory
/// （与配置文件同目录），删除它会导致安装指纹变化 —— 这是自测点里"删配置后稳定性确认"的边界。
/// </remarks>
public sealed class DeviceIdentityProvider
{
    private const string IdentityFileName = "ClientIdentity.json";

    private readonly Lock _lock = new();

    private DeviceIdentity? _identity;
    private string? _fingerprint;
    private string? _shortId;
    private string? _machineCode;

    /// <summary>自动生成的设备名（机器名）：注册上报给服务端，作为节点自动名。</summary>
    public string AutoName { get; } = Environment.MachineName;

    /// <summary>
    /// 自定义设备名称（连接设置-服务器连接录入，可空）。注册时作为节点自定义名上报；
    /// 平台管理端改过名后以管理端为准，本机仍用它做展示与备份命名。
    /// </summary>
    public string CustomName => ResolveCustomName();

    /// <summary>设备显示名（自定义名 + 机器名，本机展示/备份命名用）。</summary>
    public string DisplayName => ComposeName(AutoName, CustomName);

    /// <summary>设备身份要素（首次访问时构建并缓存；缺少可用主标识时抛 <see cref="InvalidOperationException"/>）。</summary>
    public DeviceIdentity Identity => EnsureBuilt();

    /// <summary>安装实例 Guid（登录/单次密钥/扫码绑定与注册共用）。</summary>
    public Guid InstallGuid => EnsureBuilt().InstallGuid;

    /// <summary>安装指纹（SHA-256 十六进制小写）：只用于单次密钥/扫码/会话的设备绑定。</summary>
    public string Fingerprint
    {
        get
        {
            EnsureBuilt();
            return _fingerprint!;
        }
    }

    /// <summary>安装指纹前 <see cref="DeviceIdentityHasher.ShortIdLength"/> 位（日志/人工核对用）。</summary>
    public string ShortId
    {
        get
        {
            EnsureBuilt();
            return _shortId!;
        }
    }

    /// <summary>
    /// 机器码（软件授权用，16 字符 Crockford Base32）：在线授权、离线授权码、管理端展示用的是同一个码。
    /// 只由机器级主标识（SMBIOS UUID / 系统盘序列号）派生，**不含 InstallGuid**，重装不变。
    /// </summary>
    public string MachineCode
    {
        get
        {
            EnsureBuilt();
            return _machineCode!;
        }
    }

    /// <summary>本机首选 IPv4 地址（上报用，取不到回退 127.0.0.1）。</summary>
    public string LocalIpAddress => ResolveLocalIpv4();

    private DeviceIdentity EnsureBuilt()
    {
        lock (_lock)
        {
            if (_identity is not null)
            {
                return _identity;
            }

            Guid installGuid = LoadOrCreateInstallGuid();
            var identity = new DeviceIdentity(
                installGuid,
                QuerySmbiosUuid(),
                QuerySystemDiskSerial(),
                DeviceIdentityHasher.NormalizeMac(ResolvePrimaryMac()),
                AppInfoStore.Current.Version);

            // 先算机器码：主标识缺失时在此抛出，后续字段一个都不缓存，调用方可提示“无法读取主板/硬盘标识”。
            string machineCode;
            string primary;
            try
            {
                machineCode = DeviceIdentityHasher.MachineCode(identity);
                primary = DeviceIdentityHasher.ResolvePrimaryIdentifier(identity);
            }
            catch (InvalidOperationException ex)
            {
                throw new DeviceIdentityUnavailableException(
                    "无法读取主板/硬盘标识，无法生成机器码，请联系管理员。",
                    ex);
            }

            string fingerprint = DeviceIdentityHasher.InstallationFingerprint(primary, installGuid);

            _identity = identity;
            _machineCode = machineCode;
            _fingerprint = fingerprint;
            _shortId = fingerprint[..DeviceIdentityHasher.ShortIdLength];
            return _identity;
        }
    }

    /// <summary>取自定义设备名：配置未装配/读取异常时回空串（等价于不启用自定义前缀）。</summary>
    private static string ResolveCustomName()
    {
        try
        {
            return ConfigManager.Instance.Get<ServerConnectionSettings>().DeviceDisplayName?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>与服务端 <c>DeviceService.ComposeName(autoName, customName)</c> 同参序、同口径的拼接（幂等：已有前缀不重复拼）。</summary>
    private static string ComposeName(string autoName, string customName) =>
        string.IsNullOrWhiteSpace(customName)
            ? autoName
            : autoName.StartsWith(customName.Trim() + "-", StringComparison.OrdinalIgnoreCase)
                ? autoName
                : $"{customName.Trim()}-{autoName}";

    /// <summary>取主网卡 MAC：跳过回环/虚拟隧道，选首个已上线、含物理地址的网卡。</summary>
    private static string ResolvePrimaryMac()
    {
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                string mac = ni.GetPhysicalAddress().ToString();
                if (!string.IsNullOrEmpty(mac))
                {
                    return mac;
                }
            }
        }
        catch
        {
            // 采集失败降级为空 MAC：哈希器会规范化为空串，仍产出稳定指纹（不含 MAC 分量）
        }

        return string.Empty;
    }

    /// <summary>WMI 查询 Win32_ComputerSystemProduct.UUID (SMBIOS)。</summary>
    private static string? QuerySmbiosUuid()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\CIMV2", "SELECT UUID FROM Win32_ComputerSystemProduct");
            foreach (ManagementObject obj in searcher.Get().Cast<ManagementObject>())
            {
                string? val = obj["UUID"]?.ToString();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val.Trim();
                }
            }
        }
        catch
        {
            // WMI 查询失败，走降级
        }

        return null;
    }

    /// <summary>
    /// WMI 查询系统盘所在物理磁盘的序列号。
    /// 简化策略：取第一块物理硬盘的序列号（工控机通常单盘）。
    /// </summary>
    private static string? QuerySystemDiskSerial()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\CIMV2", "SELECT SerialNumber FROM Win32_DiskDrive");

            foreach (ManagementObject obj in searcher.Get().Cast<ManagementObject>())
            {
                string? serial = obj["SerialNumber"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(serial) && serial.Length > 1)
                {
                    return serial;
                }
            }
        }
        catch
        {
            // WMI 查询失败
        }

        return null;
    }

    private static string ResolveLocalIpv4()
    {
        try
        {
            foreach (IPAddress ip in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                {
                    return ip.ToString();
                }
            }
        }
        catch
        {
            // 忽略，走回退
        }

        return "127.0.0.1";
    }

    private static Guid LoadOrCreateInstallGuid()
    {
        string path = Path.Combine(ConfigManager.Instance.BaseDirectory, IdentityFileName);
        try
        {
            if (File.Exists(path))
            {
                ClientIdentityFile? file = JsonSerializer.Deserialize<ClientIdentityFile>(File.ReadAllText(path));
                if (file is not null && file.InstallGuid != Guid.Empty)
                {
                    return file.InstallGuid;
                }
            }
        }
        catch
        {
            // 文件损坏：重建新 Guid 覆盖，保证后续稳定
        }

        Guid created = Guid.NewGuid();
        try
        {
            Directory.CreateDirectory(ConfigManager.Instance.BaseDirectory);
            string json = JsonSerializer.Serialize(new ClientIdentityFile { InstallGuid = created });
            File.WriteAllText(path, json);
        }
        catch
        {
            // 写盘失败仍返回内存态 Guid（本次会话内稳定）
        }

        return created;
    }

    private sealed class ClientIdentityFile
    {
        public Guid InstallGuid { get; set; }
    }
}

/// <summary>
/// 本机既取不到 SMBIOS UUID 也取不到系统盘序列号：平台身份/授权入口应直接提示用户，
/// 不伪造机器码，也不降级成“账号或密钥无效”。
/// </summary>
public sealed class DeviceIdentityUnavailableException(string message, Exception innerException)
    : InvalidOperationException(message, innerException);
