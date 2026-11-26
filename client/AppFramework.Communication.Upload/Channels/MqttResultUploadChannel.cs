using AppFramework.Communication.Mqtt;
using AppFramework.Communication.Mqtt.Models;
using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Upload.Channels;

/// <summary>
/// MQTT 上传通道（E8）：接入现有 IMqttUploadClient，字段类原样保留。
/// </summary>
public sealed class MqttResultUploadChannel : IResultUploadChannel
{
    public string ChannelId => "MQTT";

    private readonly IMqttUploadClient _client;
    private readonly MqttPayloadMapper _standardMapper;
    private readonly MqttPayloadMapper _dongliMapper;
    private readonly IConfigManager _config;

    public MqttResultUploadChannel(IMqttUploadClient client, IConfigManager config)
    {
        _client = client;
        _config = config;
        _standardMapper = new MqttPayloadMapper(config, MqttPayloadChannel.Standard);
        _dongliMapper = new MqttPayloadMapper(config, MqttPayloadChannel.Dongli);
    }

    public bool IsEnabled
    {
        get
        {
            MqttSettings s = _config.Get<MqttSettings>();
            return s.StandardEnabled || s.DongliEnabled;
        }
    }

    public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        MqttSettings settings = _config.Get<MqttSettings>();

        if (settings.StandardEnabled)
        {
            MqttPayload mqtt = _standardMapper.Map(payload);
            MqttUploadResult result = await _client.PublishStandardAsync(mqtt, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                AppLogger.Info($"[MQTT] 标准通道上传成功：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
            }
            else if (result.IsCached)
            {
                // 已落盘待重发：不是失败，但不能当成“已上传”
                AppLogger.Warn($"[MQTT] 标准通道上传失败，已缓存待重发：SN={payload.SerialNumber}，{result.Message}", "Upload", category: LogCategory.External);
            }
            else
            {
                AppLogger.Warn($"[MQTT] 标准通道上传失败：SN={payload.SerialNumber}，{result.Message}", "Upload", category: LogCategory.External);
            }
        }

        if (settings.DongliEnabled)
        {
            MqttPayload mqtt = _dongliMapper.Map(payload);
            MqttUploadResult result = await _client.PublishDongliAsync(mqtt, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                AppLogger.Info($"[MQTT] 动力通道上传成功：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
            }
            else if (result.IsCached)
            {
                AppLogger.Warn($"[MQTT] 动力通道上传失败，已缓存待重发：SN={payload.SerialNumber}，{result.Message}", "Upload", category: LogCategory.External);
            }
            else
            {
                AppLogger.Warn($"[MQTT] 动力通道上传失败：SN={payload.SerialNumber}，{result.Message}", "Upload", category: LogCategory.External);
            }
        }
    }
}
