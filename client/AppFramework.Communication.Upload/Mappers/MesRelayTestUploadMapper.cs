using System.Globalization;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Core.Config.Service;

namespace AppFramework.Communication.Upload.Mappers;

/// <summary>规范模型 → MES UploadData Finishwork 请求（仅发送参与判定的项目）。</summary>
public sealed class MesRelayTestUploadMapper : IUploadPayloadMapper<MesRelayFinishworkRequest>
{
    private readonly IConfigManager? _config;
    private readonly MesRelayApiSettings? _staticSettings;

    public MesRelayTestUploadMapper(IConfigManager config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    /// <summary>测试接缝：直接固定设置，不依赖配置系统。</summary>
    public MesRelayTestUploadMapper(MesRelayApiSettings settings)
    {
        _staticSettings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public MesRelayFinishworkRequest Map(TestResultUploadPayload payload) => Map(payload, payload?.ModuleId);

    public MesRelayFinishworkRequest Map(TestResultUploadPayload payload, string? moduleId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        MesRelayApiSettings settings = _staticSettings ?? _config!.Get<MesRelayApiSettings>();
        MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, moduleId);

        MesRelayFinishworkRequest request = new()
        {
            LineCode = endpoint.LineCode,
            WorkStationCode = endpoint.WorkStationCode,
            Sn = payload.SerialNumber,
            IsOk = payload.OverallOk,
            WorkStationResult = payload.OverallOk ? 10 : 20,
        };

        foreach (UploadTestItem item in payload.Items)
        {
            if (!item.IsJudged)
            {
                continue;
            }

            request.CheckDetailList.Add(new MesRelayFinishworkCheckDetail
            {
                ItemCode = item.ItemName,
                ItemName = item.ItemName,
                ItemValue = item.Value is double value
                    ? FormatNumber(value)
                    : item.StringValue ?? string.Empty,
                IsOk = item.IsOk,
                ItemResult = item.IsOk ? 10 : 20,
                ItemTime = payload.FinishedAt,
                UpperLimit = FormatNumber(item.MaxValue),
                LowerLimit = FormatNumber(item.MinValue),
                StandardValue = item.StandardValue is double standard
                    ? FormatNumber(standard)
                    : item.MinValue is double min && item.MaxValue is double max
                        ? FormatNumber((min + max) / 2)
                        : string.Empty,
            });
        }

        return request;
    }

    /// <summary>定点/科学计数均保留，避免电容法拉值等微小量被固定小数位舍入为 0。</summary>
    private static string FormatNumber(double? value) =>
        value?.ToString("G17", CultureInfo.InvariantCulture) ?? string.Empty;
}
