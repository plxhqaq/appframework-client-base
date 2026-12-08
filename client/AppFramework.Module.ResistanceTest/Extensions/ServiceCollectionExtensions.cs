using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.Testing;
using AppFramework.Service.Profile.Manager;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.ResistanceTest.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddResistanceTestSystem(
        this IServiceCollection services, ResistanceTestDefinition definition,
        Func<IServiceProvider, IResistanceTestEngine> engineFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(engineFactory);

        services.AddSingleton(InstrumentCommandCoordinator.Shared);
        services.AddKeyedSingleton<IResistanceTestEngine>(definition.ModuleId, (provider, _) => engineFactory(provider));
        services.AddKeyedSingleton<ResistanceTestSubStationRunner>(definition.ModuleId, (provider, _) => new ResistanceTestSubStationRunner(
            definition,
            provider.GetRequiredKeyedService<IResistanceTestEngine>(definition.ModuleId),
            provider.GetRequiredService<InstrumentCommandCoordinator>()));
        services.AddKeyedSingleton<ResistanceTestStateMachineFactory>(definition.ModuleId, (provider, _) => new ResistanceTestStateMachineFactory(
            provider.GetRequiredService<IProfileManager>(),
            provider.GetRequiredService<IStateMachineManager>(),
            provider.GetRequiredService<IHardwareRegistry>(),
            provider.GetRequiredKeyedService<ResistanceTestSubStationRunner>(definition.ModuleId),
            definition,
            ScopedPreTestValidation.Create(provider, definition.ModuleId),
            provider.GetService<IRetestLimitGate>()));
        return services;
    }
}
