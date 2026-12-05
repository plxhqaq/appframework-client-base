// ============================================================================
//  文件：IScanExternalValidation.cs
//  说明：扫码工步的外部准入校验入口。实现方按「模块声明的绑定」选择端点，
//        不再由基类直接吃全局流水线（MesRelay 只服务四个电阻模块，
//        其它模块的校验是 MES 过漏站 TestPermit193）。
// ============================================================================

namespace AppFramework.Module.Integration;

/// <summary>扫码工步外部校验：按模块声明端点执行，返回 null = 放行。</summary>
public interface IScanExternalValidation
{
    /// <summary>
    /// 执行外部准入校验。
    /// </summary>
    /// <param name="barcode">清洗后的条码</param>
    /// <param name="stationNumber">工位号</param>
    /// <param name="stationName">工位名称</param>
    /// <param name="moduleId">测试模块标识（绑定解析键，自动写入请求）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>null = 放行；非 null = 拒绝提示（可直接写入 ErrorMessage）</returns>
    Task<string?> ValidateAsync(
        string barcode,
        int stationNumber,
        string stationName,
        string moduleId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 可归属到具体集成端点的校验器。路由按模块绑定只执行匹配端点的校验器，
/// 避免「配了 MesRelay 开关但模块根本不该走 MesRelay」的隐式串联。
/// </summary>
public interface IIntegrationEndpointScopedValidator
{
    /// <summary>校验器所属端点标识（如 "Mes" / "MesRelay"）。</summary>
    string EndpointId { get; }
}
