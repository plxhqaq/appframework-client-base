using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.DataSend;
using AppFramework.Communication.WebApi.DataSend.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Upload.Channels;

/// <summary>
/// 数采上传通道（E7）：接入现有 IDataSendApiClient，字段类原样保留。
/// </summary>
public sealed class DataSendResultUploadChannel : IResultUploadChannel
{
    public string ChannelId => "DataSend";

    private readonly IDataSendApiClient _client;
    private readonly DataSendValueMapper _mapper;
    private readonly IConfigManager _config;

    public DataSendResultUploadChannel(IDataSendApiClient client, IConfigManager config)
    {
        _client = client;
        _config = config;
        _mapper = new DataSendValueMapper(config);
    }

    public bool IsEnabled => _config.Get<DataSendApiSettings>().DataSendEnabled;

    public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        DataSendApiSettings settings = _config.Get<DataSendApiSettings>();
        DataSendValue value = _mapper.Map(payload);

        ApiResult<DataSendResponse> result = await _client.SendValueAsync(
            value,
            enableCacheRetry: settings.DataSendEnableDiskCache,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            AppLogger.Info($"[DataSend] 上传成功：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
        }
        else
        {
            // 失败必须同样落日志：否则传输通/业务拒会被当成“已上传”
            AppLogger.Warn($"[DataSend] 上传失败：SN={payload.SerialNumber}，{result.Message}", "Upload", category: LogCategory.External);
        }
    }
}
