using AppFramework.Core.Config;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;

namespace AppFramework.Communication.Mqtt
{
    /// <summary>
    /// MQTT 上传接口配置，独立保存为 MqttApi.json。
    /// 由配置系统托管，修改该 json 文件后无需重启即可生效。
    /// </summary>
    [ConfigFile("MqttApi")]
    public sealed class MqttSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        // ── 共享连接 ──

        /// <summary>
        /// MQTT 服务端 IP 地址
        /// </summary>
        public string BrokerIp { get; set; } = "10.1.17.160";

        /// <summary>
        /// MQTT 服务端端口（默认 1883，无加密 TCP）
        /// </summary>
        public int Port { get; set; } = 1883;

        /// <summary>
        /// 连接超时（秒）
        /// </summary>
        public int ConnectTimeoutSeconds { get; set; } = 10;

        /// <summary>
        /// 断线重连间隔（秒）
        /// </summary>
        public int ReconnectIntervalSeconds { get; set; } = 5;

        /// <summary>
        /// 心跳保活时间（秒）
        /// </summary>
        public int KeepAliveSeconds { get; set; } = 60;

        /// <summary>
        /// 用户名（如服务端需要认证则填写）
        /// </summary>
        public string Username { get; set; } = string.Empty;

        /// <summary>
        /// 密码（如服务端需要认证则填写）
        /// </summary>
        public string Password { get; set; } = string.Empty;

        // ── 磁盘缓存 ──

        /// <summary>
        /// 是否启用磁盘缓存（连接断开时缓存数据，恢复后自动重发）
        /// </summary>
        public bool EnableDiskCache { get; set; } = true;

        /// <summary>
        /// 磁盘缓存目录（相对路径基于应用程序根目录，每个主题自动创建子目录）
        /// </summary>
        public string CacheDirectory { get; set; } = "MqttCache";

        // ── 标准 MQTT 通道 ──

        /// <summary>
        /// 标准 MQTT 通道是否启用
        /// </summary>
        public bool StandardEnabled { get; set; }

        /// <summary>
        /// 标准 MQTT 数据上传主题
        /// </summary>
        public string StandardTopic { get; set; } = "device_data_collection";

        /// <summary>
        /// 标准 MQTT QoS 等级（0 = 最多一次，1 = 至少一次，2 = 恰好一次）
        /// </summary>
        public int StandardQosLevel { get; set; } = 1;

        /// <summary>
        /// 标准 MQTT 是否保留消息
        /// </summary>
        public bool StandardRetained { get; set; }

        /// <summary>
        /// 标准 MQTT 的设备业务编号（device_id）；留空时回退机器名
        /// </summary>
        public string StandardDeviceId { get; set; } = string.Empty;

        /// <summary>
        /// 标准 MQTT 的设备类型（device_type）
        /// </summary>
        public string StandardDeviceType { get; set; } = string.Empty;

        /// <summary>
        /// 标准 MQTT 的工位/产线编码（stationcode）；留空时回退上报内容的工位号
        /// </summary>
        public string StandardStationCode { get; set; } = string.Empty;

        // ── 动力 MQTT 通道 ──

        /// <summary>
        /// 动力 MQTT 通道是否启用（默认关闭，需现场按需开启）
        /// </summary>
        public bool DongliEnabled { get; set; }

        /// <summary>
        /// 动力 MQTT 数据上传主题
        /// </summary>
        public string DongliTopic { get; set; } = "dongli_device_data_collection";

        /// <summary>
        /// 动力 MQTT QoS 等级
        /// </summary>
        public int DongliQosLevel { get; set; } = 1;

        /// <summary>
        /// 动力 MQTT 是否保留消息
        /// </summary>
        public bool DongliRetained { get; set; }

        /// <summary>
        /// 动力 MQTT 的设备业务编号（device_id）；留空时回退机器名
        /// </summary>
        public string DongliDeviceId { get; set; } = string.Empty;

        /// <summary>
        /// 动力 MQTT 的设备类型（device_type）
        /// </summary>
        public string DongliDeviceType { get; set; } = string.Empty;

        /// <summary>
        /// 动力 MQTT 的工位/产线编码（stationcode）；留空时回退上报内容的工位号
        /// </summary>
        public string DongliStationCode { get; set; } = string.Empty;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
