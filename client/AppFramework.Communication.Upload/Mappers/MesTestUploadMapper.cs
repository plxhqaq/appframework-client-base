using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;

namespace AppFramework.Communication.Upload.Mappers;

/// <summary>
/// MES 测试结果上传映射器：规范模型 → MesTestUploadRequest。
/// K11：字段类不改动，仅读取属性赋值。
/// <para>
/// 设备名称的落点对齐老程序（<c>StateCompleted.SendTestUploadValues</c>）：
/// 「上传接口 → MES 过站上报卡片 → 设备名称」只填 <c>fixtureid</c>（机台编码），
/// <c>computerid</c>（机器编号/电脑名称）仍是本机机器名——两者填反会让 MES 认错机台。
/// </para>
/// </summary>
public sealed class MesTestUploadMapper : IUploadPayloadMapper<MesTestUploadRequest>
{
    private readonly IConfigManager _config;

    public MesTestUploadMapper(IConfigManager config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public MesTestUploadRequest Map(TestResultUploadPayload payload)
    {
        MesTestUploadRequest request = new()
        {
            ProductId = payload.SerialNumber,

            // 机器编号固定取电脑名称；设备名称不能放这里（老程序 computerid = Environment.MachineName）
            ComputerId = Environment.MachineName,

            // 设备名称只进机台编码：取 MES 接口配置，未配置时回退机器名
            FixtureId = DeviceNameResolver.Resolve(_config.Get<MesApiSettings>().DeviceName),
            TestResult = payload.OverallOk ? "Pass" : "Fail",
            Station = payload.StationName,
        };

        foreach (UploadTestItem item in payload.Items)
        {
            if (!item.IsJudged) continue;

            MesTestUploadItem uploadItem = new()
            {
                ParamName = item.ItemName,
                ParamValue = item.DisplayValue,
            };

            if (item.IsOk)
            {
                request.PassedItems.Add(uploadItem);
            }
            else
            {
                request.FailedItems.Add(uploadItem);
            }
        }

        return request;
    }
}
