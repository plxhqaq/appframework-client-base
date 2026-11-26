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
/// </summary>
public sealed class MesResultUploadChannel : IResultUploadChannel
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

    public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        MesApiSettings settings = _config.Get<MesApiSettings>();
        MesTestUploadRequest request = _mapper.Map(payload);

        ApiResult<MesTestUploadResponse> result = await _client.UploadTestResultAsync(
            request,
            enableCacheRetry: settings.TestUploadEnableDiskCache,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            AppLogger.Info($"[MES] 测试结果上传成功：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
        }
        else
        {
            AppLogger.Warn($"[MES] 测试结果上传失败：SN={payload.SerialNumber}，{result.Message}", "Upload", category: LogCategory.External);
        }
    }
}
