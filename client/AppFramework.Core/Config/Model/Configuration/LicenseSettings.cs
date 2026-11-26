using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model.Base;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 软件授权（有效期）客户端策略参数。
    /// <para>
    /// 这里只放「客户端自己的节奏」：多久校验一次、多早开始提示、时钟容差多大。
    /// 到期日、宽限天数等**判定事实**一律来自服务端签名快照或离线授权码，刻意不做成本地可改项，
    /// 否则现场改配置即可延长授权，管控形同虚设。
    /// </para>
    /// <para>
    /// 公钥同样不在此处提供覆盖项：公钥可被替换就等于没有授权，换钥必须发版（见 LicenseToken）。
    /// </para>
    /// </summary>
    [ConfigFile("LicenseSettings")]
    public class LicenseSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>在线校验周期（小时）。过大则吊销/续期生效慢，过小则增加服务端压力；默认 6 小时</summary>
        [ConfigRange(1, 168)]
        public int CheckIntervalHours { get; set; } = 6;

        /// <summary>即将到期提示阈值（天）。剩余天数不大于该值时启动提示 + 常驻卡片；默认 30 天</summary>
        [ConfigRange(1, 3650)]
        public int ExpiringSoonDays { get; set; } = 30;

        /// <summary>
        /// 时钟回拨容差（小时）。本地时间比「服务端锚点 + 单调增量」推算值回退超过该值即判定时区异常并锁定；
        /// 自动校时/夏令时导致的小幅抖动不应误伤，默认 1 小时
        /// </summary>
        [ConfigRange(0, 72)]
        public int ClockSkewToleranceHours { get; set; } = 1;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
