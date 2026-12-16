using System.Reflection;
using AppFramework.Module;
using AppFramework.Orchestration.Stations;
using AppFramework.Services;
using AppFramework.ViewModels.Home;
using Xunit;

namespace AppFramework.Client.Tests.Home;

public sealed class HomeStationColumnsTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(8, 4)]
    public void StationColumns_ClampToOneThroughFour(int stationCount, int expectedColumns)
    {
        IStationRuntime[] runtimes = Enumerable.Range(1, stationCount)
            .Select(number => CreateRuntime(number))
            .ToArray();
        FakeOrchestrator orchestrator = new(runtimes);

        HomeViewModel viewModel = new(orchestrator, new FakeFactory());

        Assert.Equal(stationCount, viewModel.Stations.Count);
        Assert.Equal(expectedColumns, viewModel.StationColumns);
    }

    [Fact]
    public void StationGroups_GroupSixIndependentStationsByTestType()
    {
        IStationRuntime[] runtimes = Enumerable.Range(1, 6)
            .Select(number => CreateRuntime(number))
            .ToArray();
        Dictionary<string, ITestModuleDescriptor> modules = new()
        {
            ["工位1"] = CreateModule("EcgInternalResistance", "MOD_InternalResistance"),
            ["工位2"] = CreateModule("EcgInternalResistance", "MOD_InternalResistance"),
            ["工位3"] = CreateModule("InsulationResistance", "MOD_InsulationResistance"),
            ["工位4"] = CreateModule("InsulationResistance", "MOD_InsulationResistance"),
            ["工位5"] = CreateModule("Capacitance", "MOD_Capacitance"),
            ["工位6"] = CreateModule("Capacitance", "MOD_Capacitance"),
        };

        HomeViewModel viewModel = new(new FakeOrchestrator(runtimes, modules), new MarkerFactory());

        Assert.True(viewModel.IsGrouped);
        Assert.Equal(3, viewModel.StationGroups.Count);
        Assert.Equal(
            ["EcgInternalResistance", "InsulationResistance", "Capacitance"],
            viewModel.StationGroups.Select(g => g.ModuleId));
        Assert.All(viewModel.StationGroups, group => Assert.Equal(2, group.Items.Count));
        Assert.All(viewModel.StationGroups, group => Assert.Equal(2, group.Columns));
        Assert.Equal(
            ["工位1", "工位2", "工位3", "工位4", "工位5", "工位6"],
            viewModel.Stations.Cast<MarkerStationVm>().Select(s => s.StationName));
    }

    [Fact]
    public void StationGroups_DisabledForSingleTestType()
    {
        IStationRuntime[] runtimes = Enumerable.Range(1, 2)
            .Select(number => CreateRuntime(number))
            .ToArray();
        Dictionary<string, ITestModuleDescriptor> modules = new()
        {
            ["工位1"] = CreateModule("Capacitance", "MOD_Capacitance"),
            ["工位2"] = CreateModule("Capacitance", "MOD_Capacitance"),
        };

        HomeViewModel viewModel = new(new FakeOrchestrator(runtimes, modules), new MarkerFactory());

        Assert.False(viewModel.IsGrouped);
        Assert.Single(viewModel.StationGroups);
        Assert.Equal(2, viewModel.StationGroups[0].Items.Count);
        Assert.Equal(2, viewModel.StationColumns);
    }

    private static ITestModuleDescriptor CreateModule(string moduleId, string displayNameKey)
    {
        ITestModuleDescriptor descriptor = DispatchProxy.Create<ITestModuleDescriptor, ModuleProxy>();
        ModuleProxy proxy = (ModuleProxy)(object)descriptor;
        proxy.ModuleId = moduleId;
        proxy.DisplayNameKey = displayNameKey;
        return descriptor;
    }

    private sealed class MarkerStationVm(string stationName)
    {
        public string StationName { get; } = stationName;
    }

    private sealed class MarkerFactory : IStationViewModelFactory
    {
        public object Create(IStationRuntime context, ITestModuleDescriptor? module) => new MarkerStationVm(context.StationName);
    }

    private class ModuleProxy : DispatchProxy
    {
        public string ModuleId { get; set; } = string.Empty;
        public string DisplayNameKey { get; set; } = string.Empty;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name switch
            {
                "get_ModuleId" => ModuleId,
                "get_DisplayNameKey" => DisplayNameKey,
                _ => targetMethod?.ReturnType.IsValueType == true
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null,
            };
    }

    private static IStationRuntime CreateRuntime(int stationNumber)
    {
        IStationRuntime runtime = DispatchProxy.Create<IStationRuntime, RuntimeProxy>();
        RuntimeProxy proxy = (RuntimeProxy)(object)runtime;
        proxy.StationNumber = stationNumber;
        proxy.StationName = $"工位{stationNumber}";
        return runtime;
    }

    private class RuntimeProxy : DispatchProxy
    {
        public int StationNumber { get; set; }
        public string StationName { get; set; } = string.Empty;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name switch
            {
                "get_StationNumber" => StationNumber,
                "get_StationName" => StationName,
                _ => targetMethod?.ReturnType.IsValueType == true
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null,
            };
    }

    private sealed class FakeOrchestrator : IStationOrchestrator
    {
        private readonly IReadOnlyDictionary<string, ITestModuleDescriptor>? _modules;

        public FakeOrchestrator(
            IReadOnlyList<IStationRuntime> runtimes,
            IReadOnlyDictionary<string, ITestModuleDescriptor>? modules = null)
        {
            StationRuntimes = runtimes;
            _modules = modules;
        }

        public IReadOnlyList<IStationRuntime> StationRuntimes { get; }
        public int ConfiguredStationCount => StationRuntimes.Count;
        public event EventHandler? StationsInitialized { add { } remove { } }
        public IStationRuntime? GetStationRuntime(string stationName) => null;
        public ITestModuleDescriptor? GetStationModule(string stationName)
            => _modules is not null && _modules.TryGetValue(stationName, out ITestModuleDescriptor? module) ? module : null;
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StartAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<RebindResult> RebindAsync(CancellationToken cancellationToken = default) => Task.FromResult(new RebindResult(false, 0, []));
        public void ApplyChannelBindings() { }
        public void ApplyChannelScaling() { }
    }

    private sealed class FakeFactory : IStationViewModelFactory
    {
        public object Create(IStationRuntime context, ITestModuleDescriptor? module) => new object();
    }
}
