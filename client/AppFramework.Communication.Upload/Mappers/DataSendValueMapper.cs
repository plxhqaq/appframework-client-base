using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.DataSend;
using AppFramework.Communication.WebApi.DataSend.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;

namespace AppFramework.Communication.Upload.Mappers;

/// <summary>
/// 数采上传映射器：规范模型 → DataSendValue。
/// K11：字段类不改动。
/// </summary>
public sealed class DataSendValueMapper : IUploadPayloadMapper<DataSendValue>
{
    private readonly IConfigManager _config;

    public DataSendValueMapper(IConfigManager config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public DataSendValue Map(TestResultUploadPayload payload)
    {
        DataSendValue value = new()
        {
            // 设备名称取数采接口配置（「上传接口 → 数采平台上传卡片」），留空回退机器名
            DeviceName = DeviceNameResolver.Resolve(_config.Get<DataSendApiSettings>().DeviceName),
            SnCode = payload.SerialNumber,
            Outcome = payload.OverallOk ? "OK" : "NG",
            SendTime = payload.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss"),
            FileName = payload.ArchiveName ?? string.Empty,
        };

        foreach (UploadTestItem item in payload.Items)
        {
            value.Data[item.ItemName] = item.DisplayValue;
        }

        return value;
    }
}
