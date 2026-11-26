using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.IoT;
using AppFramework.Communication.WebApi.IoT.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;

namespace AppFramework.Communication.Upload.Mappers;

/// <summary>
/// IoT 数据采集上传映射器：规范模型 → IoTDataCollectRequest。
/// K11：字段类不改动。
/// </summary>
public sealed class IoTDataCollectMapper : IUploadPayloadMapper<IoTDataCollectRequest>
{
    private readonly IConfigManager _config;

    public IoTDataCollectMapper(IConfigManager config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    /// <summary>IoT 平台要求的固定站点标识（从设置注入）</summary>
    public string Site { get; set; } = string.Empty;

    /// <summary>活动 ID（从设置注入）</summary>
    public string ActivityId { get; set; } = string.Empty;

    /// <summary>数据收集组版本号（从设置注入）</summary>
    public string DcGroupRevision { get; set; } = string.Empty;

    public IoTDataCollectRequest Map(TestResultUploadPayload payload)
    {
        IoTDataCollectRequest request = new()
        {
            Site = Site,
            ActivityId = ActivityId,
            // 设备名称取 IoT 接口配置（「上传接口 → IoT 监控数据上报卡片」），留空回退机器名
            Resource = DeviceNameResolver.Resolve(_config.Get<IoTApiSettings>().DeviceName),
            DcGroupRevision = DcGroupRevision,
            SendTime = payload.FinishedAt,
            Sfc = payload.SerialNumber,
            IsOk = payload.OverallOk,
        };

        foreach (UploadTestItem item in payload.Items)
        {
            request.ParametricDataArray.Add(new IoTParameter
            {
                Name = item.ItemName,
                Value = item.DisplayValue,
                Type = item.Value.HasValue ? ParameterDataType.Number : ParameterDataType.Text,
                Unit = item.Unit ?? string.Empty,
            });
        }

        return request;
    }
}
