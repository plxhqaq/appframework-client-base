using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Communication.Mqtt.Cache;
using AppFramework.Communication.Mqtt.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Service.Cache;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace AppFramework.Communication.Mqtt
{
    /// <summary>
    /// 基于 MQTTnet 的 MQTT 数据上传客户端实现。
    /// 共享一条 MQTT 连接，同时支持标准 MQTT 和动力 MQTT 两个发布通道。
    /// 配置来自 <see cref="MqttSettings"/>（MqttApi.json），修改后下次调用即生效。
    /// </summary>
    public sealed class MqttUploadClient : IMqttUploadClient
    {
        /// <summary>
        /// 日志来源标识
        /// </summary>
        public const string LogSource = "MqttUpload";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly IConfigManager _config;
        private readonly IAppLogger _logger;
        private readonly IDiskCacheService? _diskCache;

        private const string CacheCategory = "MqttUpload";

        private IMqttClient? _mqttClient;
        private int _isFlushing;

        // §3.7-3：连接过程用 SemaphoreSlim 异步串行化，替代原先在 lock 内调同步 Connect() 的做法
        private readonly SemaphoreSlim _connectSemaphore = new(1, 1);
        // §3.7-2：重连单飞标志——保证同一时刻只有一个重连循环在跑（0=空闲,1=进行中）
        private int _isReconnecting;
        // §3.7-2：指数退避上限（秒），防止 broker 长时间不可用时退避无限增长
        private const double MaxReconnectBackoffSeconds = 60d;
        private bool _disposed;

        public MqttUploadClient(IConfigManager config, IAppLogger logger, IDiskCacheService? diskCache = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _diskCache = diskCache;

            // §3.7-1：客户端实例与断线回调均在构造期一次性建立——
            // 断线回调绝不能再放到 ConnectAsync 内（旧写法每次连接都 +=，导致重复订阅与多协程并发重连）。
            _mqttClient = new MqttFactory().CreateMqttClient();
            _mqttClient.DisconnectedAsync += OnDisconnectedAsync;
        }

        #region 连接状态

        /// <inheritdoc />
        public bool IsConnected => _mqttClient?.IsConnected ?? false;

        /// <inheritdoc />
        public int CacheCount => _diskCache?.Count(CacheCategory) ?? 0;

        #endregion

        #region 连接管理

        /// <inheritdoc />
        public async Task<MqttUploadResult> ConnectAsync(CancellationToken cancellationToken = default)
        {
            if (IsConnected)
            {
                return MqttUploadResult.Success(LanguageManager.Instance["MQTT_AlreadyConnected"]);
            }

            // §3.7-3：用 SemaphoreSlim 异步串行化连接过程（可重入安全：重连循环、发布前自动连接均经此）
            await _connectSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (IsConnected)
                {
                    return MqttUploadResult.Success(LanguageManager.Instance["MQTT_AlreadyConnected"]);
                }

                try
                {
                    MqttSettings settings = _config.Get<MqttSettings>();

                    // _mqttClient 已在构造期创建并订阅断线回调（§3.7-1），此处仅确保非空（防御 Dispose 后重建）
                    _mqttClient ??= new MqttFactory().CreateMqttClient();

                    MqttClientOptions options = new MqttClientOptionsBuilder()
                        .WithTcpServer(settings.BrokerIp, settings.Port)
                        .WithClientId(Guid.NewGuid().ToString("N"))
                        .WithKeepAlivePeriod(TimeSpan.FromSeconds(settings.KeepAliveSeconds))
                        .WithTimeout(TimeSpan.FromSeconds(settings.ConnectTimeoutSeconds))
                        .WithCredentials(
                            string.IsNullOrEmpty(settings.Username) ? null : settings.Username,
                            string.IsNullOrEmpty(settings.Password) ? null : settings.Password)
                        .Build();

                    using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    cts.CancelAfter(TimeSpan.FromSeconds(settings.ConnectTimeoutSeconds));
                    await _mqttClient.ConnectAsync(options, cts.Token).ConfigureAwait(false);

                    _logger.Info(string.Format(LanguageManager.Instance["MQTT_Connected"], settings.BrokerIp, settings.Port), LogSource, category: LogCategory.External);

                    // 连接成功后异步刷新磁盘缓存
                    if (_diskCache is not null && _diskCache.Count(CacheCategory) > 0)
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(1000).ConfigureAwait(false);
                                await FlushCacheAsync().ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                _logger.Error(string.Format(LanguageManager.Instance["MQTT_CacheError"], ex.Message), ex, LogSource, category: LogCategory.External);
                            }
                        });
                    }

                    return MqttUploadResult.Success(string.Format(LanguageManager.Instance["MQTT_Connected"], settings.BrokerIp, settings.Port));
                }
                catch (Exception ex)
                {
                    _logger.Error(string.Format(LanguageManager.Instance["MQTT_ConnectFailed"], ex.Message), ex, LogSource, category: LogCategory.External);
                    return MqttUploadResult.Fail(string.Format(LanguageManager.Instance["MQTT_ConnectFailed"], ex.Message), ex);
                }
            }
            finally
            {
                _connectSemaphore.Release();
            }
        }

        /// <summary>
        /// §3.7-1/2：断线回调（构造期一次性订阅）。断线后进入带指数退避 + 抖动的单飞重连循环。
        /// 单飞由 <see cref="_isReconnecting"/> 保证：已有循环在跑则直接返回，杜绝多协程并发重连。
        /// </summary>
        private async Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs args)
        {
            // G2-8：无异常原因时走完整单键，避免「原因键拼入断线句」的多键拼句
            _logger.Warn(args.Exception is null
                ? LanguageManager.Instance["MQTT_DisconnectedUnknown"]
                : string.Format(LanguageManager.Instance["MQTT_Disconnected"], args.Exception.Message), LogSource, category: LogCategory.External);

            if (_disposed)
            {
                return;
            }

            // 单飞：仅第一个断线事件启动重连循环，其余直接退出
            if (Interlocked.CompareExchange(ref _isReconnecting, 1, 0) != 0)
            {
                return;
            }

            try
            {
                MqttSettings settings = _config.Get<MqttSettings>();
                int attempt = 0;
                while (!_disposed && !IsConnected)
                {
                    attempt++;
                    // 指数退避（以 ReconnectIntervalSeconds 为基数，逐次翻倍，封顶 MaxReconnectBackoffSeconds）+ ±50% 抖动
                    // 阶段 4 D2：公式收口到 RetryPolicy。旧写法把位移卡在 2^5，默认基数 5s 下第 4 次就到 60s 封顶，
                    // 两种算法在默认配置下等价；只有把基数人为配成 1s～2s 时，新写法才会继续爬到 60s 封顶（即注释所述的本意）。
                    TimeSpan backoff = RetryPolicy.ExponentialBackoff(
                        TimeSpan.FromSeconds(settings.ReconnectIntervalSeconds),
                        attempt,
                        TimeSpan.FromSeconds(MaxReconnectBackoffSeconds),
                        jitter: true);

                    await Task.Delay(backoff).ConfigureAwait(false);
                    if (_disposed || IsConnected)
                    {
                        break;
                    }

                    MqttUploadResult result = await ConnectAsync().ConfigureAwait(false);
                    if (result.IsSuccess)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["MQTT_ReconnectFail"], ex.Message), ex, LogSource, category: LogCategory.External);
            }
            finally
            {
                Interlocked.Exchange(ref _isReconnecting, 0);
            }
        }

        /// <inheritdoc />
        public async Task<MqttUploadResult> DisconnectAsync(CancellationToken cancellationToken = default)
        {
            if (!IsConnected)
            {
                return MqttUploadResult.Success(LanguageManager.Instance["MQTT_NotConnected"]);
            }

            try
            {
                MqttClientDisconnectOptions disconnectOptions = new MqttClientDisconnectOptionsBuilder()
                    .WithReason(MqttClientDisconnectOptionsReason.NormalDisconnection)
                    .Build();
                await _mqttClient!.DisconnectAsync(disconnectOptions).ConfigureAwait(false);

                _logger.Info(LanguageManager.Instance["MQTT_DisconnectDone"], LogSource, category: LogCategory.External);
                return MqttUploadResult.Success(LanguageManager.Instance["MQTT_DisconnectDone"]);
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["MQTT_DisconnectFail"], ex.Message), ex, LogSource, category: LogCategory.External);
                return MqttUploadResult.Fail(string.Format(LanguageManager.Instance["MQTT_DisconnectFail"], ex.Message), ex);
            }
        }

        #endregion

        #region 数据发布 - 标准通道

        /// <inheritdoc />
        public Task<MqttUploadResult> PublishStandardAsync(MqttPayload payload, CancellationToken cancellationToken = default)
        {
            MqttSettings settings = _config.Get<MqttSettings>();
            return PublishPayloadAsync(settings.StandardTopic, settings.StandardQosLevel, settings.StandardRetained, payload, settings, cancellationToken);
        }

        /// <inheritdoc />
        public Task<MqttUploadResult> PublishStandardJsonAsync(string jsonPayload, CancellationToken cancellationToken = default)
        {
            MqttSettings settings = _config.Get<MqttSettings>();
            return PublishJsonInternalAsync(settings.StandardTopic, settings.StandardQosLevel, settings.StandardRetained, jsonPayload, settings, LanguageManager.Instance["MQTT_Standard"], cancellationToken);
        }

        #endregion

        #region 数据发布 - 动力通道

        /// <inheritdoc />
        public Task<MqttUploadResult> PublishDongliAsync(MqttPayload payload, CancellationToken cancellationToken = default)
        {
            MqttSettings settings = _config.Get<MqttSettings>();
            return PublishPayloadAsync(settings.DongliTopic, settings.DongliQosLevel, settings.DongliRetained, payload, settings, cancellationToken);
        }

        /// <inheritdoc />
        public Task<MqttUploadResult> PublishDongliJsonAsync(string jsonPayload, CancellationToken cancellationToken = default)
        {
            MqttSettings settings = _config.Get<MqttSettings>();
            return PublishJsonInternalAsync(settings.DongliTopic, settings.DongliQosLevel, settings.DongliRetained, jsonPayload, settings, LanguageManager.Instance["MQTT_Dongli"], cancellationToken);
        }

        #endregion

        #region 数据发布 - 双通道

        /// <inheritdoc />
        public async Task<IReadOnlyList<MqttUploadResult>> PublishAllAsync(MqttPayload payload, CancellationToken cancellationToken = default)
        {
            Task<MqttUploadResult> standardTask = PublishStandardAsync(payload, cancellationToken);
            Task<MqttUploadResult> dongliTask = PublishDongliAsync(payload, cancellationToken);
            await Task.WhenAll(standardTask, dongliTask).ConfigureAwait(false);
            return [standardTask.Result, dongliTask.Result];
        }

        #endregion

        #region 磁盘缓存

        /// <inheritdoc />
        public async Task<int> FlushCacheAsync(CancellationToken cancellationToken = default)
        {
            if (_diskCache is null || _diskCache.Count(CacheCategory) == 0)
            {
                return 0;
            }

            if (Interlocked.CompareExchange(ref _isFlushing, 1, 0) != 0)
            {
                _logger.Debug(LanguageManager.Instance["MQTT_CacheFlushInProgress"], LogSource, category: LogCategory.External);
                return 0;
            }

            try
            {
                if (!IsConnected)
                {
                    _logger.Debug(LanguageManager.Instance["MQTT_SkipCacheRefresh"], LogSource, category: LogCategory.External);
                    return 0;
                }

                List<DiskCacheItem> cachedItems = _diskCache.LoadAll(CacheCategory);
                _logger.Info(string.Format(LanguageManager.Instance["MQTT_CacheRefreshStart"], cachedItems.Count), LogSource, category: LogCategory.External);

                int successCount = 0;
                int failCount = 0;

                foreach (DiskCacheItem item in cachedItems)
                {
                    if (!IsConnected)
                    {
                        int remaining = cachedItems.Count - successCount - failCount;
                        _logger.Warn(string.Format(LanguageManager.Instance["MQTT_CacheRefreshAbort"], successCount, remaining), LogSource, category: LogCategory.External);
                        break;
                    }

                    try
                    {
                        MqttCacheMetadata? meta = JsonSerializer.Deserialize<MqttCacheMetadata>(item.PayloadJson, JsonOptions);
                        if (meta is null)
                        {
                            _diskCache.Delete(CacheCategory, item.FileName);
                            continue;
                        }

                        MqttSettings settings = _config.Get<MqttSettings>();
                        MqttApplicationMessage message = new MqttApplicationMessageBuilder()
                            .WithTopic(meta.Topic)
                            .WithPayload(Encoding.UTF8.GetBytes(meta.PayloadJson))
                            .WithQualityOfServiceLevel(MapQosLevel(meta.QosLevel))
                            .WithRetainFlag(meta.Retained)
                            .Build();

                        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        cts.CancelAfter(TimeSpan.FromSeconds(settings.ConnectTimeoutSeconds));
                        await _mqttClient!.PublishAsync(message, cts.Token).ConfigureAwait(false);

                        _diskCache.Delete(CacheCategory, item.FileName);
                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        _logger.Error(string.Format(LanguageManager.Instance["MQTT_CacheSendFail"], ex.Message, item.FileName), ex, LogSource, category: LogCategory.External);
                        failCount++;
                        break;
                    }
                }

                _logger.Info(string.Format(LanguageManager.Instance["MQTT_CacheRefreshDone"], successCount, failCount), LogSource, category: LogCategory.External);
                return successCount;
            }
            finally
            {
                Interlocked.Exchange(ref _isFlushing, 0);
            }
        }

        #endregion

        #region 私有方法

        private Task<MqttUploadResult> PublishPayloadAsync(
            string topic, int qosLevel, bool retained,
            MqttPayload payload, MqttSettings settings,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(payload);

            if (payload.Header is not null && payload.Header.Timestamp == 0)
            {
                payload.Header.Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }

            string jsonPayload;
            try
            {
                jsonPayload = JsonSerializer.Serialize(payload, JsonOptions);
            }
            catch (Exception ex)
            {
                return Task.FromResult(MqttUploadResult.Fail(string.Format(LanguageManager.Instance["MQTT_SerializeFail"], ex.Message), ex));
            }

            return PublishJsonInternalAsync(topic, qosLevel, retained, jsonPayload, settings, topic, cancellationToken);
        }

        private async Task<MqttUploadResult> PublishJsonInternalAsync(
            string topic, int qosLevel, bool retained,
            string jsonPayload, MqttSettings settings,
            string describe,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(jsonPayload))
            {
                return MqttUploadResult.Fail(LanguageManager.Instance["MQTT_EmptyPayload"]);
            }

            // §3.7-3：未连接时异步自动连接（ConnectAsync 内部由 SemaphoreSlim 串行化），
            // 替代原先在 lock (_publishLock) 内调同步 Connect() 的写法——消除 sync-over-async。
            if (!IsConnected)
            {
                _logger.Debug(string.Format(LanguageManager.Instance["MQTT_AutoConnect"], describe), LogSource, category: LogCategory.External);
                MqttUploadResult connectResult = await ConnectAsync(cancellationToken).ConfigureAwait(false);
                if (!connectResult.IsSuccess)
                {
                    if (_diskCache is not null)
                    {
                        string? fileName = CacheToDisk(topic, qosLevel, retained, jsonPayload);
                        _logger.Info(string.Format(LanguageManager.Instance["MQTT_CachedToDisk"], fileName, topic), LogSource, category: LogCategory.External);
                        return MqttUploadResult.Cached(LanguageManager.Instance["MQTT_CachedReturn"], jsonPayload);
                    }
                    return MqttUploadResult.Fail(LanguageManager.Instance["MQTT_AutoConnectFail"], connectResult.Exception, jsonPayload);
                }
            }

            try
            {
                MqttApplicationMessage message = new MqttApplicationMessageBuilder()
                    .WithTopic(topic)
                    .WithPayload(Encoding.UTF8.GetBytes(jsonPayload))
                    .WithQualityOfServiceLevel(MapQosLevel(qosLevel))
                    .WithRetainFlag(retained)
                    .Build();

                using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(settings.ConnectTimeoutSeconds));
                await _mqttClient!.PublishAsync(message, cts.Token).ConfigureAwait(false);

                _logger.Debug(string.Format(LanguageManager.Instance["MQTT_PublishSuccess"], topic), LogSource, category: LogCategory.External);
                return MqttUploadResult.Success(LanguageManager.Instance["MQTT_PublishSuccessReturn"], jsonPayload);
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["MQTT_PublishFail"], ex.Message), ex, LogSource, category: LogCategory.External);

                if (_diskCache is not null)
                {
                    string? fileName = CacheToDisk(topic, qosLevel, retained, jsonPayload);
                    _logger.Info(string.Format(LanguageManager.Instance["MQTT_PublishFailCached"], fileName, topic), LogSource, category: LogCategory.External);
                    return MqttUploadResult.Cached(string.Format(LanguageManager.Instance["MQTT_PublishFailCachedReturn"], ex.Message), jsonPayload);
                }

                return MqttUploadResult.Fail(string.Format(LanguageManager.Instance["MQTT_PublishFail"], ex.Message), ex, jsonPayload);
            }
        }

        private string? CacheToDisk(string topic, int qosLevel, bool retained, string jsonPayload)
        {
            try
            {
                MqttCacheMetadata meta = new()
                {
                    Topic = topic,
                    QosLevel = qosLevel,
                    Retained = retained,
                    PayloadJson = jsonPayload
                };
                DiskCacheItem item = new()
                {
                    Category = CacheCategory,
                    Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    PayloadJson = JsonSerializer.Serialize(meta, JsonOptions)
                };
                return _diskCache?.Save(item);
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["MQTT_CacheToDiskFail"], ex.Message), ex, LogSource, category: LogCategory.External);
                return null;
            }
        }

        private static MqttQualityOfServiceLevel MapQosLevel(int qosLevel)
        {
            return qosLevel switch
            {
                0 => MqttQualityOfServiceLevel.AtMostOnce,
                1 => MqttQualityOfServiceLevel.AtLeastOnce,
                2 => MqttQualityOfServiceLevel.ExactlyOnce,
                _ => MqttQualityOfServiceLevel.AtLeastOnce
            };
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (_mqttClient is { IsConnected: true })
                {
                    _mqttClient.DisconnectAsync().GetAwaiter().GetResult();
                }
                _mqttClient?.Dispose();
            }
            catch
            {
                // 释放时忽略异常
            }

            _disposed = true;
            GC.SuppressFinalize(this);
        }

        #endregion
    }
}
