// ============================================================================
//  文件：IModuleIntegrationContribution.cs
//  说明：模块描述符的第八面（opt-in）：声明本模块使用的外部集成端点与用途。
//        校验端点只由模块声明，框架不得按 ModuleId 猜测。
//        默认空列表 = 不接入新路由（迁移过渡期沿用旧全局校验器/通道规则）。
// ============================================================================

namespace AppFramework.Module.Integration;

/// <summary>
/// 模块对集成端点的绑定声明。
/// </summary>
/// <param name="EndpointId">端点标识（如 "Mes" / "MesRelay"）</param>
/// <param name="Uses">用途位标志</param>
/// <param name="UploadExclusive">true = 上传只发绑定端点（对应「仅 MES 中转」的电阻模块）</param>
public sealed record ModuleIntegrationBinding(
    string EndpointId,
    IntegrationUse Uses,
    bool UploadExclusive = false);

/// <summary>模块集成绑定贡献面（<see cref="ITestModuleDescriptor"/> 第八面）。</summary>
public interface IModuleIntegrationContribution
{
    /// <summary>
    /// 本模块声明的端点绑定；空列表 = 未声明（保持迁移前行为）。
    /// 声明 <see cref="IntegrationUse.PreTestValidation"/> 后，扫码工步的外部校验只调用
    /// 绑定端点对应的校验器，未绑定的端点绝不参与。
    /// </summary>
    IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings => [];
}
