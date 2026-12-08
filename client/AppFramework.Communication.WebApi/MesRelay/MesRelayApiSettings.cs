using AppFramework.Core.Config;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;

namespace AppFramework.Communication.WebApi.MesRelay;

/// <summary>MES UploadData 接口配置（独立保存 MesRelayApi.json，热更新生效）。</summary>
[ConfigFile("MesRelayApi")]
public sealed class MesRelayApiSettings : IConfigItem
{
    public int Version { get; set; } = 1;

    /// <summary>内阻模块 UploadData 接口总开关。</summary>
    public bool Enabled { get; set; }

    /// <summary>四个测试类型共用的 UploadData 服务 Base URL；客户端追加 /UploadData/StartworkCheck 或 /UploadData/Finishwork。</summary>
    public string UploadUrl { get; set; } = string.Empty;

    /// <summary>内阻模块是否启用开工检查。</summary>
    public bool StartworkCheckEnabled { get; set; }

    /// <summary>内阻模块是否启用完工上传；默认开启以兼容已有上传配置。</summary>
    public bool FinishworkEnabled { get; set; } = true;

    /// <summary>产线编码。</summary>
    public string LineCode { get; set; } = string.Empty;

    /// <summary>完工上传失败时是否写入失败缓存重发队列。</summary>
    public bool EnableDiskCache { get; set; }

    /// <summary>失败缓存的文件夹名（重发根目录下的子文件夹）。</summary>
    public string CacheDirectory { get; set; } = "MesRelayCache";

    /// <summary>工位编码；留空时使用内阻模块的英文 ModuleId。</summary>
    public string WorkStationCode { get; set; } = InternalResistanceModuleId;

    [ConfigRange(1, 300, DecimalPlaces = 0, Increment = 1)]
    public int TimeoutSeconds { get; set; } = 30;

    // 以下为旧 TestStation 报文字段，仅保留用于读取/回写历史配置；UploadData 不再发送。
    public string Factory { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string InspectionItem { get; set; } = string.Empty;
    public string AssetNo { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string PnCode { get; set; } = string.Empty;

    /// <summary>
    /// 绝缘电阻、电容、ECG 电阻的独立开关与产线/工位配置，共用顶层 UploadUrl。
    /// ModuleId 精确匹配；内阻继续使用本类顶层字段，未知或缺失配置绝不回退到其它模块。
    /// </summary>
    public List<MesRelayTypeEndpointSettings> TypeEndpoints { get; set; } = [];

    public const string InternalResistanceModuleId = "InternalResistance";

    public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
}

/// <summary>单个测试类型的 UploadData 端点及独立开关。</summary>
public sealed class MesRelayTypeEndpointSettings
{
    public string ModuleId { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public bool StartworkCheckEnabled { get; set; }

    /// <summary>是否启用完工上传；默认开启以兼容已有类型端点配置。</summary>
    public bool FinishworkEnabled { get; set; } = true;

    public string LineCode { get; set; } = string.Empty;

    /// <summary>工位编码；留空时使用精确的英文 ModuleId。</summary>
    public string WorkStationCode { get; set; } = string.Empty;

    [ConfigRange(1, 300, DecimalPlaces = 0, Increment = 1)]
    public int TimeoutSeconds { get; set; } = 30;

    // 旧 TestStation 报文字段仅保留配置兼容，UploadData 不再发送。
    public string Factory { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string AssetNo { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string PnCode { get; set; } = string.Empty;
    public string InspectionItem { get; set; } = string.Empty;
}

/// <summary>解析后的上传端点，不引用配置容器，便于客户端、映射器和校验器共享同一纯路由规则。</summary>
public sealed record MesRelayResolvedEndpointSettings
{
    public required string ModuleId { get; init; }
    public required bool Enabled { get; init; }
    public required string UploadUrl { get; init; }
    public required bool StartworkCheckEnabled { get; init; }
    public required bool FinishworkEnabled { get; init; }
    public required string LineCode { get; init; }
    public required string WorkStationCode { get; init; }
    public required int TimeoutSeconds { get; init; }

    /// <summary>true 表示命中 TypeEndpoints；内阻使用顶层兼容配置。</summary>
    public required bool IsTypeEndpoint { get; init; }
}

/// <summary>MES UploadData 端点纯解析器。四个电阻家族模块各自路由，缺失/禁用均不跨模块回退。</summary>
public static class MesRelayEndpointResolver
{
    public const string InternalResistanceModuleId = MesRelayApiSettings.InternalResistanceModuleId;
    public const string InsulationResistanceModuleId = "InsulationResistance";
    public const string CapacitanceModuleId = "Capacitance";
    public const string EcgResistanceModuleId = "EcgResistance";

    public static IReadOnlyList<string> TypeModuleIds { get; } =
    [
        InsulationResistanceModuleId,
        CapacitanceModuleId,
        EcgResistanceModuleId,
    ];

    public static IReadOnlyList<string> AllModuleIds { get; } =
    [
        InternalResistanceModuleId,
        .. TypeModuleIds,
    ];

    public static bool IsTypeModule(string? moduleId) =>
        moduleId is InsulationResistanceModuleId or CapacitanceModuleId or EcgResistanceModuleId;

    public static bool IsKnownModule(string? moduleId) =>
        moduleId is InternalResistanceModuleId or InsulationResistanceModuleId or CapacitanceModuleId or EcgResistanceModuleId;

    public static MesRelayResolvedEndpointSettings Resolve(MesRelayApiSettings? settings, string? moduleId)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (moduleId == InternalResistanceModuleId)
        {
            return new MesRelayResolvedEndpointSettings
            {
                ModuleId = moduleId,
                Enabled = settings.Enabled,
                UploadUrl = settings.UploadUrl ?? string.Empty,
                StartworkCheckEnabled = settings.StartworkCheckEnabled,
                FinishworkEnabled = settings.FinishworkEnabled,
                LineCode = settings.LineCode ?? string.Empty,
                WorkStationCode = DefaultWorkStationCode(settings.WorkStationCode, moduleId),
                TimeoutSeconds = settings.TimeoutSeconds,
                IsTypeEndpoint = false,
            };
        }

        if (moduleId is InsulationResistanceModuleId or CapacitanceModuleId or EcgResistanceModuleId)
        {
            MesRelayTypeEndpointSettings? endpoint = settings.TypeEndpoints?.FirstOrDefault(
                candidate => candidate is not null
                    && string.Equals(candidate.ModuleId, moduleId, StringComparison.Ordinal));

            return new MesRelayResolvedEndpointSettings
            {
                ModuleId = moduleId,
                Enabled = endpoint?.Enabled ?? false,
                UploadUrl = settings.UploadUrl ?? string.Empty,
                StartworkCheckEnabled = endpoint?.StartworkCheckEnabled ?? false,
                FinishworkEnabled = endpoint?.FinishworkEnabled ?? false,
                LineCode = endpoint?.LineCode ?? string.Empty,
                WorkStationCode = DefaultWorkStationCode(endpoint?.WorkStationCode, moduleId),
                TimeoutSeconds = endpoint?.TimeoutSeconds ?? 30,
                IsTypeEndpoint = true,
            };
        }

        // 空/未知 ModuleId 不属于任何已知类型，不能借用内阻或其它类型的地址。
        return new MesRelayResolvedEndpointSettings
        {
            ModuleId = string.IsNullOrWhiteSpace(moduleId) ? string.Empty : moduleId,
            Enabled = false,
            UploadUrl = string.Empty,
            StartworkCheckEnabled = false,
            FinishworkEnabled = false,
            LineCode = string.Empty,
            WorkStationCode = string.Empty,
            TimeoutSeconds = 30,
            IsTypeEndpoint = false,
        };
    }

    private static string DefaultWorkStationCode(string? configured, string moduleId) =>
        string.IsNullOrWhiteSpace(configured) ? moduleId : configured.Trim();

    public static string? FindDuplicateWorkStationCode(MesRelayApiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return AllModuleIds
            .Select(moduleId => Resolve(settings, moduleId).WorkStationCode)
            .GroupBy(code => code, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .FirstOrDefault();
    }
}
