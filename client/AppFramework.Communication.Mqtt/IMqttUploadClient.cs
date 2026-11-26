using AppFramework.Communication.Mqtt.Models;

namespace AppFramework.Communication.Mqtt
{
    /// <summary>
    /// MQTT 数据上传客户端接口。
    /// 统一封装标准 MQTT 和动力 MQTT 两个上传通道，
    /// 提供连接管理、数据发布、磁盘缓存刷新等能力。
    /// 配置来自 <see cref="MqttSettings"/>（MqttApi.json），修改后下次调用即生效。
    /// 对外只提供异步入口（阶段 4 D1b：已删除 8 个 <c>[Obsolete]</c> 同步包装器，全仓零调用者）；
    /// 同步等待只留在 <see cref="IDisposable.Dispose"/> 这类必须是同步的合同里。
    /// </summary>
    public interface IMqttUploadClient : IDisposable
    {
        // ── 连接状态 ──

        /// <summary>
        /// 当前是否已连接 MQTT 服务器
        /// </summary>
        bool IsConnected { get; }

        /// <summary>
        /// 磁盘缓存中待发送的数据条数
        /// </summary>
        int CacheCount { get; }

        // ── 连接管理 ──

        /// <summary>
        /// 异步连接 MQTT 服务器
        /// </summary>
        Task<MqttUploadResult> ConnectAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 异步断开 MQTT 连接
        /// </summary>
        Task<MqttUploadResult> DisconnectAsync(CancellationToken cancellationToken = default);

        // ── 数据发布 - 标准通道 ──

        /// <summary>
        /// 异步通过标准 MQTT 上传数据
        /// </summary>
        Task<MqttUploadResult> PublishStandardAsync(MqttPayload payload, CancellationToken cancellationToken = default);

        /// <summary>
        /// 异步通过标准 MQTT 上传 JSON 字符串
        /// </summary>
        Task<MqttUploadResult> PublishStandardJsonAsync(string jsonPayload, CancellationToken cancellationToken = default);

        // ── 数据发布 - 动力通道 ──

        /// <summary>
        /// 异步通过动力 MQTT 上传数据
        /// </summary>
        Task<MqttUploadResult> PublishDongliAsync(MqttPayload payload, CancellationToken cancellationToken = default);

        /// <summary>
        /// 异步通过动力 MQTT 上传 JSON 字符串
        /// </summary>
        Task<MqttUploadResult> PublishDongliJsonAsync(string jsonPayload, CancellationToken cancellationToken = default);

        // ── 数据发布 - 双通道 ──

        /// <summary>
        /// 异步同时通过标准和动力 MQTT 上传相同数据，返回两个通道的结果
        /// </summary>
        Task<IReadOnlyList<MqttUploadResult>> PublishAllAsync(MqttPayload payload, CancellationToken cancellationToken = default);

        // ── 磁盘缓存 ──

        /// <summary>
        /// 异步刷新磁盘缓存：按时间戳顺序发送所有缓存数据，发送成功后删除缓存文件
        /// </summary>
        /// <returns>成功发送的缓存数据条数</returns>
        Task<int> FlushCacheAsync(CancellationToken cancellationToken = default);
    }
}
