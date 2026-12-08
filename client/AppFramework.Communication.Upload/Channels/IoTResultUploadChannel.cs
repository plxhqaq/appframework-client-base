using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.IoT;
using AppFramework.Communication.WebApi.IoT.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Upload.Channels;

/// <summary>
/// IoT 数据采集上传通道（E6）：接入现有 IIoTApiClient，字段类原样保留。
/// <para>
/// 实现 <see cref="IUploadRetryChannel"/>：失败缓存重发的开关与文件夹来自 IoTApi.json
/// 的测试结果上传段；网络不通/超时/5xx 判为可重试，业务明确拒绝不重试。
/// </para>
/// </summary>
public sealed class IoTResultUploadChannel : IUploadRetryChannel
{
    public string ChannelId => "IoT";

    private readonly IIoTApiClient _client;
    private readonly IoTDataCollectMapper _mapper;
    private readonly IConfigManager _config;

    public IoTResultUploadChannel(IIoTApiClient client, IConfigManager config)
    {
        _client = client;
        _config = config;
        _mapper = new IoTDataCollectMapper(config);
    }

    public bool IsEnabled => _config.Get<IoTApiSettings>().DataCollectEnabled;

    public UploadRetryPolicy RetryPolicy
    {
        get
        {
            IoTApiSettings settings = _config.Get<IoTApiSettings>();
            return new UploadRetryPolicy(settings.DataCollectEnableDiskCache, settings.DataCollectCacheDirectory);
        }
    }

    public async Task<UploadAttemptOutcome> TryUploadAsync(
        TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        IoTDataCollectRequest request = _mapper.Map(payload);
        ApiResult<IoTResponse> result = await _client
            .SendDataCollectAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (result.IsSuccess)
        {
            return UploadAttemptOutcome.Ok();
        }

        string message = $"HTTP {result.StatusCode}：{result.Message}";
        return !result.HasResponse || result.StatusCode >= 500
            ? UploadAttemptOutcome.Retry(message, result.Exception)
            : UploadAttemptOutcome.Reject(message);
    }

    public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        UploadAttemptOutcome outcome = await TryUploadAsync(payload, cancellationToken).ConfigureAwait(false);
        if (outcome.IsSuccess)
        {
            AppLogger.Info($"[IoT] 数据上传成功：SFC={payload.SerialNumber}", "Upload", category: LogCategory.External);
        }
        else
        {
            AppLogger.Warn($"[IoT] 数据上传失败：SFC={payload.SerialNumber}，{outcome.Message ?? outcome.Error?.Message}", "Upload", category: LogCategory.External);
        }
    }
}
