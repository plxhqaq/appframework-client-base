using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AppFramework.Communication.Mqtt;
using AppFramework.Communication.Mqtt.Models;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Service;

namespace AppFramework.Communication.Upload.Mappers;

/// <summary>MQTT 上报通道（标准/动力）：两套配置各自持有设备标识，报文结构相同。</summary>
public enum MqttPayloadChannel
{
    /// <summary>标准 MQTT 通道</summary>
    Standard,

    /// <summary>动力 MQTT 通道</summary>
    Dongli,
}

/// <summary>
/// MQTT 上传映射器：规范模型 → MqttPayload。
/// 设备标识按通道取各自配置（对齐老程序 MqttStandard/MqttDongli 的 DeviceId/DeviceType/StationCode）；
/// 设备 ID 留空时回退机器名（MQTT 设备标识只有通道页一处配置，不另设通用设备名），
/// 工位编码留空时回退上报内容的工位号。
/// </summary>
public sealed class MqttPayloadMapper : IUploadPayloadMapper<MqttPayload>
{
    /// <summary>本机内网 IPv4（进程内缓存；报文 ip_address 字段用，取不到时为空）</summary>
    private static readonly Lazy<string> LocalIpv4 = new(ResolveLocalIpv4, isThreadSafe: true);

    private readonly IConfigManager _config;
    private readonly MqttPayloadChannel _channel;

    public MqttPayloadMapper(IConfigManager config, MqttPayloadChannel channel = MqttPayloadChannel.Standard)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _channel = channel;
    }

    public MqttPayload Map(TestResultUploadPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        MqttSettings settings = _config.Get<MqttSettings>();
        bool isStandard = _channel == MqttPayloadChannel.Standard;

        string deviceId = isStandard ? settings.StandardDeviceId : settings.DongliDeviceId;
        string deviceType = isStandard ? settings.StandardDeviceType : settings.DongliDeviceType;
        string stationCode = isStandard ? settings.StandardStationCode : settings.DongliStationCode;

        if (string.IsNullOrWhiteSpace(deviceId))
        {
            // 通道未配设备 ID 时回退机器名：MQTT 设备标识只认通道页这一处配置
            deviceId = Environment.MachineName;
        }

        MqttPayload mqtt = new()
        {
            Header = new MqttHeader
            {
                Sn = payload.SerialNumber,
                TestResults = payload.OverallOk ? "PASS" : "FAIL",
                StationCode = string.IsNullOrWhiteSpace(stationCode) ? payload.StationNumber : stationCode.Trim(),
                Timestamp = payload.FinishedAt.ToUnixTimeMilliseconds(),
            },
            Body = new MqttBody
            {
                DeviceId = deviceId.Trim(),
                DeviceType = deviceType.Trim(),
                IpAddress = LocalIpv4.Value,
            },
        };

        foreach (UploadTestItem item in payload.Items)
        {
            mqtt.Body.Parameters.Add(new MqttParameter
            {
                ParamKey = item.ItemName,
                ParamValue = item.Value,
                ParamStr = ResolveParamStr(item),
                MinThreshold = item.MinValue ?? 0,
                MaxThreshold = item.MaxValue ?? 0,
                TestResults = item.IsOk ? "PASS" : "FAIL",
                Unit = item.Unit ?? string.Empty,
                ElapsedMs = (item.ElapsedMs ?? 0).ToString("F3"),
                Remark = item.Remark ?? string.Empty,
            });
        }

        // 报文尾部追加时间戳参数与 machindata（对齐老程序 SendDongliMqttData）
        long sendTimestampMs = payload.FinishedAt.ToUnixTimeMilliseconds();
        string pressureUnit = payload.Items
            .Select(static item => item.Unit)
            .FirstOrDefault(static unit => !string.IsNullOrEmpty(unit)) ?? string.Empty;
        double totalElapsedMs = (payload.RunTimeSeconds ?? 0) * 1000d;

        mqtt.Body.Parameters.Add(new MqttParameter
        {
            ParamKey = SendTimeStampParamKey,
            ParamValue = sendTimestampMs,
            ParamStr = payload.FinishedAt.ToString("yyyy-MM-dd_HH:mm:ss.fff"),
            MinThreshold = 0,
            MaxThreshold = 0,
            TestResults = string.Empty,
            Unit = pressureUnit,
            ElapsedMs = "0",
            Remark = SendTimeStampParamKey,
        });

        mqtt.Body.Machindata["sendtimestamp_ms"] = sendTimestampMs.ToString();
        mqtt.Body.Machindata["elapsed_ms"] = totalElapsedMs.ToString("F3");

        return mqtt;
    }

    /// <summary>报文尾部时间戳参数的 param_key（对齐老程序）</summary>
    private const string SendTimeStampParamKey = "SendTimeStampMs";

    /// <summary>
    /// 参数状态文字（param_str）：优先字符串值；否则按测试项名后缀
    /// `_Pressure` / `_Displacement` 给出老程序同名字段（Pressure / Displacement）；
    /// 其余模块回退备注/空串（与改造前一致）。
    /// </summary>
    private static string ResolveParamStr(UploadTestItem item)
    {
        if (!string.IsNullOrEmpty(item.StringValue))
        {
            return item.StringValue;
        }

        if (item.ItemName.EndsWith("_Pressure", StringComparison.OrdinalIgnoreCase))
        {
            return "Pressure";
        }

        if (item.ItemName.EndsWith("_Displacement", StringComparison.OrdinalIgnoreCase))
        {
            return "Displacement";
        }

        return item.Remark ?? string.Empty;
    }

    /// <summary>取本机首个已启用的非回环 IPv4 地址；取不到时返回空串（不影响上报）。</summary>
    private static string ResolveLocalIpv4()
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation address in nic.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork
                        && !IPAddress.IsLoopback(address.Address))
                    {
                        return address.Address.ToString();
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
            // 网卡枚举失败（驱动/权限异常）时留空，报文仍可上报
        }

        return string.Empty;
    }
}
