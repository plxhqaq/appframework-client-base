using System.Reflection;
using AppFramework.Module;
using AppFramework.Orchestration.Stations;
using AppFramework.Services;
using AppFramework.ViewModels.Home;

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
        public FakeOrchestrator(IReadOnlyList<IStationRuntime> runtimes) => StationRuntimes = runtimes;
        public IReadOnlyList<IStationRuntime> StationRuntimes { get; }
        public int ConfiguredStationCount => StationRuntimes.Count;
        public event EventHandler? StationsInitialized { add { } remove { } }
        public IStationRuntime? GetStationRuntime(string stationName) => null;
        public ITestModuleDescriptor? GetStationModule(string stationName) => null;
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
