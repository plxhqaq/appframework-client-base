using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.InternalResistance.Testing;
using AppFramework.Service.Profile.Manager;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.InternalResistance.Extensions;

/// <summary>内腔电阻模块服务注册扩展（与 HipotTest/TorqueTest 同构）。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册内腔电阻系统：仪器命令闸（双子站共用一台仪器的串行闸）、子站执行器、状态机工厂。
    /// 采集/PLC/状态机/数据处理/档案等共享基础设施由宿主组合根统一注册，本方法不重复声明。
    /// </summary>
    public static IServiceCollection AddInternalResistanceSystem(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(InstrumentCommandCoordinator.Shared);
        services.AddSingleton(provider => new InternalResistanceSubStationRunner(
            provider.GetRequiredService<InstrumentCommandCoordinator>()));
        services.AddSingleton(provider => new InternalResistanceStateMachineFactory(
            provider.GetRequiredService<IProfileManager>(),
            provider.GetRequiredService<IStateMachineManager>(),
            provider.GetRequiredService<IHardwareRegistry>(),
            provider.GetRequiredService<InternalResistanceSubStationRunner>(),
            ScopedPreTestValidation.Create(provider, InternalResistanceContext.ModuleIdValue),
            provider.GetService<IRetestLimitGate>()));
        return services;
    }
}
