using AppFramework.Core.Config;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;

namespace AppFramework.Communication.WebApi.Mes
{
    /// <summary>
    /// MES 接口配置，独立保存为 MesApi.json。
    /// 由配置系统托管，修改该 json 文件后无需重启即可生效。
    /// 三个功能各自独立使能：测试序列号校验（TestPermit）、
    /// MES 接口上传（SendValues）与 TestUpload 接口上传。
    /// </summary>
    [ConfigFile("MesApi")]
    public sealed class MesApiSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>
        /// 报文里的设备名称（机台编码）：校验 fixtureid、过站上报 DEVICENO、结果上传 fixtureid 共用此值。
        /// 留空时回退机器名。
        /// </summary>
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>
        /// 是否启用测试序列号校验（过漏站校验 TestPermit 接口）
        /// </summary>
        public bool TestPermitEnabled { get; set; } = false;

        /// <summary>
        /// 是否启用 MES 接口上传（过站数据上报 SendValues 接口）
        /// </summary>
        public bool SendValuesEnabled { get; set; } = false;

        /// <summary>
        /// MES 接口上传失败时是否启用磁盘缓存（待网络恢复后重发）
        /// </summary>
        public bool SendValuesEnableDiskCache { get; set; } = false;

        /// <summary>
        /// MES 接口上传的磁盘缓存目录（相对路径基于应用根目录）
        /// </summary>
        public string SendValuesCacheDirectory { get; set; } = "MesSendValueCache";

        /// <summary>
        /// MES 接口上传是否异步执行（独立线程上传，不阻塞状态机运行）
        /// </summary>
        public bool SendValuesAsyncUpload { get; set; } = false;

        /// <summary>
        /// 是否启用 TestUpload 接口上传（装备测试结果上传）
        /// </summary>
        public bool TestUploadEnabled { get; set; } = false;

        /// <summary>
        /// TestUpload 接口上传失败时是否启用磁盘缓存（待网络恢复后重发）
        /// </summary>
        public bool TestUploadEnableDiskCache { get; set; } = false;

        /// <summary>
        /// TestUpload 接口上传的磁盘缓存目录（相对路径基于应用根目录）
        /// </summary>
        public string TestUploadCacheDirectory { get; set; } = "MesUploadTestCache";

        /// <summary>
        /// TestUpload 接口上传是否异步执行（独立线程上传，不阻塞状态机运行）
        /// </summary>
        public bool TestUploadAsyncUpload { get; set; } = false;

        /// <summary>
        /// Token 接口地址。clientId / clientSecret 由客户端按查询串附加，
        /// 因此此处只需填写不带查询串的基础地址；若已自带查询串也可，客户端会用 &amp; 续接。
        /// </summary>
        public string TokenUrl { get; set; } = "http://10.1.17.91:8085/api/api-system/system/token/genToken";

        /// <summary>
        /// Token 接口的客户端标识
        /// </summary>
        public string ClientId { get; set; } = "1824318918383132673";

        /// <summary>
        /// Token 接口的客户端密钥。属于凭据，不写入源码，需在此配置文件中填写。
        /// </summary>
        public string ClientSecret { get; set; } = string.Empty;

        /// <summary>
        /// 过站数据上报接口地址
        /// </summary>
        public string SendValuesUrl { get; set; } = "http://10.1.17.91:8085/api/api-form/restApi/form/invokeScript/SyncSNCheckResult";

        /// <summary>
        /// 过漏站校验接口地址
        /// </summary>
        public string TestPermitUrl { get; set; } = "http://10.1.17.3:8888/TestPermit193";

        /// <summary>
        /// 装备测试结果上传接口地址
        /// </summary>
        public string TestUploadUrl { get; set; } = "http://10.1.17.3:8888/TestUpload193";

        /// <summary>
        /// 上报接口 appid 请求头的值
        /// </summary>
        public string AppId { get; set; } = "1798950767060172801";

        /// <summary>
        /// 单次请求超时（秒）。小于等于 0 时按 30 秒处理
        /// </summary>
        public int TimeoutSeconds { get; set; } = 30;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
