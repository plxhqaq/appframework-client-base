using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;
using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration;

/// <summary>
/// MES 过漏站校验器：把「测试前校验」契约接到既有 <see cref="IMesApiClient.CheckTestPermitAsync"/>。
/// <para>
/// 启用开关沿用 <see cref="MesApiSettings.TestPermitEnabled"/>（连接设置 → 校验接口）。
/// 报文落点以老程序为准确认（<c>Form1.ScanUtils_DataReceived</c> → <c>MesApiLib.TestPermitSync</c>）：
/// <c>productid</c> = 扫描到的序列号，<c>fixtureid</c> = 「上传接口 → MES 过站上报卡片」的设备名称
/// （未配置时回退机器名），<c>computerid</c> = 电脑名称。
/// </para>
/// <para>
/// 机台编码只能取设备名称：工位识别码（<c>&gt;!`GUID`!&lt;</c> 形式）是扫码路由码，只在本应用内部使用，
/// MES 不认识它，老程序也没有这层映射；设备名称填进 <c>computerid</c> 同样会让 MES
/// 把记录挂错机台，两处都不能迁就。真正的工装码应由扫码枪逐件录入，
/// 等接入工装码管理系统的校验器时再作为独立字段加入契约。
/// </para>
/// 实现内不抛异常：网络不可达、超时、MES 明确拒绝都折算成拒绝结论（fail-closed）。
/// </summary>
public sealed class MesTestPermitValidator : IPreTestValidator, IIntegrationEndpointScopedValidator
{
    /// <summary>校验器标识（同时是界面提示前缀）</summary>
    public const string ValidatorKey = "MES";

    /// <inheritdoc />
    public string EndpointId => IntegrationEndpointIds.Mes;

    private readonly IMesApiClient _client;
    private readonly IConfigManager _config;

    public MesTestPermitValidator(IMesApiClient client, IConfigManager config)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    /// <inheritdoc />
    public string ValidatorId => ValidatorKey;

    /// <inheritdoc />
    public bool IsEnabled => _config.Get<MesApiSettings>().TestPermitEnabled;

    /// <inheritdoc />
    public async Task<PreTestValidationResult> ValidateAsync(
        PreTestValidationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!IsEnabled)
        {
            return PreTestValidationResult.Permit(ValidatorId);
        }

        // 机台编码恒取设备名称（老程序 fixtureid = MesSendDeviceName）；
        // 未配置时 DeviceNameResolver 已回退机器名，与其它上传通道的取值口径一致。
        // 校验请求里没有工装码：工位识别码是扫码路由码，不能顶替机台编码。
        string deviceName = DeviceNameResolver.Resolve(_config.Get<MesApiSettings>().DeviceName);
        MesTestPermitRequest permitRequest = new()
        {
            ProductId = request.SerialNumber,
            FixtureId = deviceName,

            // 机器编号保持 DTO 默认（电脑名称）；设备名称只作机台编码，填到 computerid 会让 MES 认错机台
            Station = request.StationName,
            ManufacturingOrder = request.ManufacturingOrder ?? string.Empty,
        };

        ApiResult<MesTestPermitResponse> result;
        try
        {
            result = await _client.CheckTestPermitAsync(permitRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 契约要求不抛异常：接口层未兜住的情况在这里折算成拒绝
            return PreTestValidationResult.Reject(
                ValidatorId,
                "MES_UNREACHABLE",
                $"MES 校验接口调用异常：{ex.Message}");
        }

        if (!result.IsSuccess)
        {
            return PreTestValidationResult.Reject(
                ValidatorId,
                "MES_UNREACHABLE",
                string.IsNullOrWhiteSpace(result.Message) ? "MES 校验接口调用失败" : result.Message);
        }

        MesTestPermitResponse? permit = result.Data;
        if (permit is null)
        {
            return PreTestValidationResult.Reject(ValidatorId, "MES_EMPTY_RESPONSE", "MES 未返回校验结果");
        }

        if (!permit.IsPermitted)
        {
            return PreTestValidationResult.Reject(
                ValidatorId,
                string.IsNullOrWhiteSpace(permit.ErrorCode) ? null : permit.ErrorCode,
                string.IsNullOrWhiteSpace(permit.ErrorInfo) ? "MES 不允许该序列号进入测试" : permit.ErrorInfo);
        }

        return PreTestValidationResult.Permit(ValidatorId);
    }
}
