// ============================================================================
//  文件：ServiceCollectionExtensions.cs
//  说明：伺服压机测试系统服务注册扩展方法。
// ============================================================================

using AppFramework.Module.ServoPress;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Upload;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Module.ServoPress.Extensions;

/// <summary>
/// 伺服压机测试系统服务注册扩展方法。
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册伺服压机测试系统（状态机工厂 + 采样器 + 参数下发器 + 上传编排）。
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <remarks>
    /// 与 TorqueTest/HipotTest 同构：采集/PLC/状态机/数据处理/档案等共享基础设施由组合根
    /// （宿主 <c>AddModuleInfrastructure</c>）统一注册一次，本方法只声明本模块自有服务。
    /// 工位状态机实例在运行期由 <see cref="ServoPressStateMachineFactory.CreateStationContext"/>
    /// 与 <see cref="ServoPressStateMachineFactory.CreateMachine"/> 按工位创建。
    /// </remarks>
    public static IServiceCollection AddServoPressModuleSystem(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ServoPressStateMachineFactory>();
        // 采样器/下发器按工位持有（Scoped 与每工位 DI 容器生命周期一致）
        services.TryAddScoped<ServoPressSampler>();
        services.TryAddScoped<ServoPressParameterWriter>();
        services.TryAddSingleton<ServoPressUploadContribution>(_ => ServoPressUploadContribution.Instance);

        return services;
    }
}
