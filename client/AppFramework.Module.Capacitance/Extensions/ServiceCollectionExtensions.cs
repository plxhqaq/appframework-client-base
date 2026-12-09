using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Testing;
using AppFramework.Service.Profile.Manager;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.Capacitance.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCapacitanceSystem(
        this IServiceCollection services, CapacitanceDefinition definition,
        Func<IServiceProvider, ICapacitanceEngine> engineFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(engineFactory);

        services.AddSingleton(InstrumentCommandCoordinator.Shared);
        services.AddKeyedSingleton<ICapacitanceEngine>(definition.ModuleId, (provider, _) => engineFactory(provider));
        services.AddKeyedSingleton<CapacitanceSubStationRunner>(definition.ModuleId, (provider, _) => new CapacitanceSubStationRunner(
            definition,
            provider.GetRequiredKeyedService<ICapacitanceEngine>(definition.ModuleId),
            provider.GetRequiredService<InstrumentCommandCoordinator>()));
        services.AddKeyedSingleton<CapacitanceStateMachineFactory>(definition.ModuleId, (provider, _) => new CapacitanceStateMachineFactory(
            provider.GetRequiredService<IProfileManager>(),
            provider.GetRequiredService<IStateMachineManager>(),
            provider.GetRequiredService<IHardwareRegistry>(),
            provider.GetRequiredKeyedService<CapacitanceSubStationRunner>(definition.ModuleId),
            definition,
            ScopedPreTestValidation.Create(provider, definition.ModuleId),
            provider.GetService<IRetestLimitGate>()));
        return services;
    }
}
