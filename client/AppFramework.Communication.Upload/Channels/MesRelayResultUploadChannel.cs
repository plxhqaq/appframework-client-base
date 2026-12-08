using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Service.Upload;

namespace AppFramework.Communication.Upload.Channels;

/// <summary>
/// MES UploadData Finishwork 上传通道；调用方仍只在测试结果落库成功后调度。
/// <para>
/// 本通道实现 <see cref="IUploadRetryChannel"/>：调度器因此能看到失败结论，
/// 一律记失败日志；网络不通/超时/5xx 判为可重试，可按 MesRelayApi.json 的开关进入失败缓存重发队列；
/// 业务明确拒绝（4xx 或业务失败）不重试，避免对同一报文无限重放。
/// </para>
/// </summary>
public sealed class MesRelayResultUploadChannel : IUploadRetryChannel
{
    private readonly IMesRelayApiClient _client;
    private readonly MesRelayTestUploadMapper _mapper;
    private readonly IConfigManager _config;

    public MesRelayResultUploadChannel(IMesRelayApiClient client, IConfigManager config)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _mapper = new MesRelayTestUploadMapper(config);
    }

    public string ChannelId => UploadChannelIds.MesRelay;

    public bool IsEnabled
    {
        get
        {
            MesRelayApiSettings settings = _config.Get<MesRelayApiSettings>();
            return MesRelayEndpointResolver.AllModuleIds.Any(moduleId =>
            {
                MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, moduleId);
                return endpoint.Enabled
                    && endpoint.FinishworkEnabled
                    && !string.IsNullOrWhiteSpace(endpoint.UploadUrl);
            });
        }
    }

    public UploadRetryPolicy RetryPolicy
    {
        get
        {
            MesRelayApiSettings settings = _config.Get<MesRelayApiSettings>();
            return new UploadRetryPolicy(settings.EnableDiskCache, settings.CacheDirectory);
        }
    }

    public async Task<UploadAttemptOutcome> TryUploadAsync(
        TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(
            _config.Get<MesRelayApiSettings>(),
            payload.ModuleId);
        if (!endpoint.Enabled
            || !endpoint.FinishworkEnabled
            || string.IsNullOrWhiteSpace(endpoint.UploadUrl))
        {
            return UploadAttemptOutcome.Reject("MES 中转站未启用、未开启完工上报或未配置 UploadUrl");
        }

        MesRelayFinishworkRequest request = _mapper.Map(payload, payload.ModuleId);
        ApiResult<MesRelayUploadDataResponse> result = await _client
            .FinishworkAsync(request, payload.ModuleId, cancellationToken)
            .ConfigureAwait(false);

        if (result.IsSuccess)
        {
            return UploadAttemptOutcome.Ok();
        }

        string message = $"HTTP {result.StatusCode}：{result.Message}";
        // 未收到响应（网络不通/超时）或服务端 5xx 值得重试；业务明确拒绝不重试。
        return !result.HasResponse || result.StatusCode >= 500
            ? UploadAttemptOutcome.Retry(message, result.Exception)
            : UploadAttemptOutcome.Reject(message);
    }

    public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        UploadAttemptOutcome outcome = await TryUploadAsync(payload, cancellationToken).ConfigureAwait(false);
        if (outcome.IsSuccess)
        {
            AppLogger.Info($"[{ChannelId}] 上传成功：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
            return;
        }

        AppLogger.Warn(
            $"[{ChannelId}] 上传失败：SN={payload.SerialNumber}，{outcome.Message ?? outcome.Error?.Message}",
            "Upload", category: LogCategory.External);
    }
}
