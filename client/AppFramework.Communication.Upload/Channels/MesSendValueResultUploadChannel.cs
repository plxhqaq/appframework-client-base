using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Service.Upload;

namespace AppFramework.Communication.Upload.Channels;

/// <summary>
/// MES 过站数据上报通道（SyncSNCheckResult / SendValues 接口）。
/// 与 <see cref="MesResultUploadChannel"/>（装备测试结果）是两条相互独立的通道：
/// 各自的启用开关、地址与缓存配置都不同，任一开启即独立上传。
/// </summary>
public sealed class MesSendValueResultUploadChannel : IUploadRetryChannel
{
    public string ChannelId => UploadChannelIds.MesSendValue;

    private readonly IMesApiClient _client;
    private readonly MesSendValueMapper _mapper;
    private readonly IConfigManager _config;

    public MesSendValueResultUploadChannel(IMesApiClient client, IConfigManager config)
    {
        _client = client;
        _config = config;
        _mapper = new MesSendValueMapper(config);
    }

    public bool IsEnabled => _config.Get<MesApiSettings>().SendValuesEnabled;

    public UploadRetryPolicy RetryPolicy
    {
        get
        {
            MesApiSettings settings = _config.Get<MesApiSettings>();
            return new UploadRetryPolicy(settings.SendValuesEnableDiskCache, settings.SendValuesCacheDirectory);
        }
    }

    public async Task<UploadAttemptOutcome> TryUploadAsync(
        TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        MesSendValue value = _mapper.Map(payload);
        ApiResult<MesSendResponse> result = await _client
            .SendValueAsync(value, cancellationToken: cancellationToken)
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
            AppLogger.Info($"[MES] 过站数据上报成功：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
        }
        else
        {
            AppLogger.Warn($"[MES] 过站数据上报失败：SN={payload.SerialNumber}，{outcome.Message ?? outcome.Error?.Message}", "Upload", category: LogCategory.External);
        }
    }
}
