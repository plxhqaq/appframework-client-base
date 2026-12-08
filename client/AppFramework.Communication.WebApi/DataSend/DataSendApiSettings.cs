using AppFramework.Core.Config;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;

namespace AppFramework.Communication.WebApi.DataSend
{
    /// <summary>
    /// 数采接口配置，独立保存为 DataSendApi.json。
    /// 由配置系统托管，修改该 json 文件后无需重启即可生效。
    /// </summary>
    [ConfigFile("DataSendApi")]
    public sealed class DataSendApiSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>
        /// 报文里的设备名称（DeviceName）。留空时回退机器名。
        /// </summary>
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>
        /// 是否启用数采上传
        /// </summary>
        public bool DataSendEnabled { get; set; } = false;

        /// <summary>
        /// 上传失败时是否启用磁盘缓存
        /// </summary>
        public bool DataSendEnableDiskCache { get; set; } = false;

        /// <summary>
        /// 失败缓存的文件夹名（重发根目录下的子文件夹）
        /// </summary>
        public string DataSendCacheDirectory { get; set; } = "DataSendCache";

        /// <summary>
        /// 数据上报接口地址
        /// </summary>
        public string DataUrl { get; set; } = "http://127.0.0.1:9081/receivedata";

        /// <summary>
        /// Token 接口地址
        /// </summary>
        public string TokenUrl { get; set; } = "http://127.0.0.1:9081/receivetoken";

        /// <summary>
        /// 单次请求超时（秒）。小于等于 0 时按 30 秒处理
        /// </summary>
        public int TimeoutSeconds { get; set; } = 30;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
