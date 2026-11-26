using AppFramework.Core.Config;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;

namespace AppFramework.Communication.WebApi.IoT
{
    /// <summary>
    /// IoT 平台接口配置，独立保存为 IoTApi.json。
    /// 由配置系统托管，修改该 json 文件后无需重启即可生效。
    /// 两个功能各自独立使能：监控数据上传（定时上报设备状态）与
    /// 测试结果上传（测试结束后上传结果，同 MES 上传语义）。
    /// </summary>
    [ConfigFile("IoTApi")]
    public sealed class IoTApiSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>
        /// 报文里的设备名称（Resource）：监控上报与结果上报共用此值。留空时回退机器名。
        /// </summary>
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>
        /// 是否启用监控数据上传（达到计时时间上报一次设备状态）
        /// </summary>
        public bool MonitorEnabled { get; set; } = false;

        /// <summary>
        /// 监控数据上报间隔（秒），达到该时间上传一次设备状态
        /// </summary>
        public int MonitorIntervalSeconds { get; set; } = 60;

        /// <summary>
        /// 是否启用测试结果上传（测试结束后上传，同 MES 上传语义）
        /// </summary>
        public bool DataCollectEnabled { get; set; } = false;

        /// <summary>
        /// 测试结果上传失败时是否启用磁盘缓存（待网络恢复后重发）
        /// </summary>
        public bool DataCollectEnableDiskCache { get; set; } = false;

        /// <summary>
        /// 测试结果上传的磁盘缓存目录（相对路径基于应用根目录）
        /// </summary>
        public string DataCollectCacheDirectory { get; set; } = "IoTDataCollectCache";

        /// <summary>
        /// 测试结果上传是否异步执行（独立线程上传，不阻塞状态机运行）
        /// </summary>
        public bool DataCollectAsyncUpload { get; set; } = false;

        /// <summary>
        /// 设备监控数据上报接口地址
        /// </summary>
        public string MonitorUrl { get; set; } = "http://10.1.17.69:5000/api/DeviceDataCollectionEx";

        /// <summary>
        /// 数据采集（按 SFC）上报接口地址
        /// </summary>
        public string DataCollectUrl { get; set; } = "http://10.1.17.69:5000/api/DataCollectForSfcEx";

        /// <summary>
        /// 单次请求超时（秒）。小于等于 0 时按 30 秒处理
        /// </summary>
        public int TimeoutSeconds { get; set; } = 30;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
