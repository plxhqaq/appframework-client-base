namespace AppFramework.Core.Licensing
{
    /// <summary>
    /// 软件授权本地状态缓存的内存模型（与磁盘上的 <c>license.bin</c> 一一对应）。
    /// <para>
    /// 为什么不再走 <c>ConfigManager</c> 的 JSON 配置：授权缓存是"客户端唯一真相"的输入，
    /// 可被手改成"未过期"就等于没有授权。故改为独立二进制文件 + HMAC（见
    /// <see cref="LicenseCacheBinaryCodec"/>），并且本类型**不带** <c>[ConfigFile]</c> 标记。
    /// </para>
    /// <para>
    /// 快照/离线码以平台契约的**原文**存放（AFLIC2 快照 Base64、AF3 离线码），而不是强类型对象：
    /// <c>AppFramework.Core</c> 不引用平台契约库，保持"配置层不依赖通信契约"的边界。
    /// 原文读取后必须重新验签才可信，解析与验签由授权服务负责。
    /// </para>
    /// <para>
    /// 容器版本已在迁移 M6 升到 2：旧平台（AFLIC1 快照 / AF2 离线码）时代的 <c>license.bin</c>
    /// 会被 <see cref="LicenseCacheBinaryCodec"/> 直接拒绝，升级后按"首次在线刷新"重建。
    /// </para>
    /// <para>
    /// 所有时间字段必须是 <see cref="DateTimeOffset"/>（带时区偏移）：跨时区/夏令时机器上
    /// 只存本地时钟值会算出错误剩余天数。
    /// </para>
    /// </summary>
    public sealed class LicenseCacheDocument
    {
        /// <summary>最近一次在线校验拿到的平台签名快照原文（AFLIC2 Base64；读取后必须验签才可信）</summary>
        public string? SnapshotToken { get; set; }

        /// <summary>平台签发的离线授权码原文（AF3；重新验签、校验机器码与产品键后才可信）</summary>
        public string? OfflineLicenseCode { get; set; }

        /// <summary>服务端下发的时间（时间锚点的起点，离线推算以此为基准）</summary>
        public DateTimeOffset? LastServerTimeUtc { get; set; }

        /// <summary>收到上述服务端时间时的本机 UTC 时间</summary>
        public DateTimeOffset? LastLocalUtc { get; set; }

        /// <summary>
        /// 本机曾出现过的最大 UTC 时间（单调值，只增不减）。
        /// 用于检测系统时间被调回：本地时间明显小于该值即判定回拨。
        /// </summary>
        public DateTimeOffset? MaxSeenLocalUtc { get; set; }

        /// <summary>最近一次弹过到期提示的日期（yyyy-MM-dd，避免同一天反复打扰；跨天重置）</summary>
        public string? LastNotifiedDate { get; set; }

        /// <summary>浅拷贝（字段全是不可变类型，读改写时用它避免半途改动影响调用方持有的实例）</summary>
        public LicenseCacheDocument Clone() => (LicenseCacheDocument)MemberwiseClone();
    }
}
