using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;

namespace AppFramework.Communication.Upload.Mappers;

/// <summary>
/// MES 过站数据上报映射器：规范模型 → MesSendValue。
/// 字段与判定取值对齐老程序现场约定（<c>CHECKRESULT</c> 为 "1"/"0" 而非 OK/NG）。
/// </summary>
public sealed class MesSendValueMapper : IUploadPayloadMapper<MesSendValue>
{
    private readonly IConfigManager _config;

    public MesSendValueMapper(IConfigManager config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public MesSendValue Map(TestResultUploadPayload payload)
    {
        return new MesSendValue
        {
            // 设备名称取 MES 接口配置（「上传接口 → MES 过站上报卡片」），留空回退机器名
            DeviceNo = DeviceNameResolver.Resolve(_config.Get<MesApiSettings>().DeviceName),
            SnNo = payload.SerialNumber,
            CheckStation = payload.StationNumber,
            CheckResult = payload.OverallOk ? "1" : "0",
            CreateTime = payload.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss.fff"),
        };
    }
}
