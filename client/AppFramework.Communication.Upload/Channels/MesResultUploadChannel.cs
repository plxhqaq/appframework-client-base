using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Upload.Channels;

/// <summary>
/// MES 测试结果上传通道（E5）：接入现有 IMesApiClient，字段类原样保留。
/// <para>
/// 实现 <see cref="IUploadRetryChannel"/>：失败缓存重发的开关与文件夹来自 MesApi.json 的
/// TestUpload 段；网络不通/超时/5xx 判为可重试，业务明确拒绝不重试。
/// </para>
/// </summary>
public sealed class MesResultUploadChannel : IUploadRetryChannel
{
    public string ChannelId => "MES";

    private readonly IMesApiClient _client;
    private readonly MesTestUploadMapper _mapper;
    private readonly IConfigManager _config;

    public MesResultUploadChannel(IMesApiClient client, IConfigManager config)
    {
        _client = client;
        _config = config;
        _mapper = new MesTestUploadMapper(config);
    }

    public bool IsEnabled => _config.Get<MesApiSettings>().TestUploadEnabled;

    public UploadRetryPolicy RetryPolicy
    {
        get
        {
            MesApiSettings settings = _config.Get<MesApiSettings>();
            return new UploadRetryPolicy(settings.TestUploadEnableDiskCache, settings.TestUploadCacheDirectory);
        }
    }

    public async Task<UploadAttemptOutcome> TryUploadAsync(
        TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        MesTestUploadRequest request = _mapper.Map(payload);
        ApiResult<MesTestUploadResponse> result = await _client
            .UploadTestResultAsync(request, cancellationToken: cancellationToken)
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
            AppLogger.Info($"[MES] 测试结果上传成功：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
        }
        else
        {
            AppLogger.Warn($"[MES] 测试结果上传失败：SN={payload.SerialNumber}，{outcome.Message ?? outcome.Error?.Message}", "Upload", category: LogCategory.External);
        }
    }
}
