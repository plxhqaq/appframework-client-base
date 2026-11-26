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
/// </summary>
public sealed class IoTResultUploadChannel : IResultUploadChannel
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

    public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        IoTApiSettings settings = _config.Get<IoTApiSettings>();
        IoTDataCollectRequest request = _mapper.Map(payload);

        ApiResult<IoTResponse> result = await _client.SendDataCollectAsync(
            request,
            enableCacheRetry: settings.DataCollectEnableDiskCache,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            AppLogger.Info($"[IoT] 数据上传成功：SFC={payload.SerialNumber}", "Upload", category: LogCategory.External);
        }
        else
        {
            AppLogger.Warn($"[IoT] 数据上传失败：SFC={payload.SerialNumber}，{result.Message}", "Upload", category: LogCategory.External);
        }
    }
}
