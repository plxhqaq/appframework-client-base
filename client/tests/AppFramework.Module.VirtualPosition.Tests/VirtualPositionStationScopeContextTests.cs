using AppFramework.Data.Processing.Extensions;
using AppFramework.Data.Processing.Tools.Python;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Extensions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Extensions;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Extensions;
using AppFramework.Module.VirtualPosition.Extensions;
using AppFramework.Service.Profile.Extensions;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// G7-7 选项②（第二增量：工位状态入每工位 <see cref="IServiceScope"/>）的确定性回归。
///
/// 这里锁定的是「工位上下文成为可由工位状态容器解析的服务」这一新契约的静态装配面：
/// 描述符的注册段把 <see cref="VirtualPositionContext"/> 登记为 Scoped 服务，解析段从该容器取出，
/// 上下文即运行时（<see cref="IStationRuntime"/>）。多工位各自建容器 → 各自一份上下文、互不串台；
/// 同一容器内重复解析得同一实例（Scoped 语义）；容器只持工位专属服务（根单例不从中解析、
/// 也不由其代管），且容器 Dispose 即回收工位专属 IDisposable 服务。
/// 另验证工厂拆成两步（建上下文 / 组装状态机）后，状态机仍正确挂到上下文并注册到管理器
///（StationManager 启动工位时靠按名解析）。
///
/// 依约束 R1：本工程自成断言、自带假硬件，不引用 TorqueTest 工程的任何类型或用例。
/// 真实启动/待机轮询/握手链路依赖 Dispatcher 与真机 PLC，不在此覆盖（归运行时冒烟）。
/// </summary>
public sealed class VirtualPositionStationScopeContextTests
{
    /// <summary>最小假 PLC：只满足上下文构造对 IPlcClient 的需要，业务方法一律抛异常占位。</summary>
    private sealed class FakePlcClient : HardwareDeviceBase, IPlcClient
    {
        public FakePlcClient() : base("VpScopeFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc) { }

        public bool IsConnected => false;

        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        protected override void Dispose(bool disposing) { }
    }

    /// <summary>最小假 PLC 管理器：按名返回同一台假 PLC（上下文只要求非空客户端）。</summary>
    private sealed class FakePlcManager : IPlcManager
    {
        private readonly IPlcClient client = new FakePlcClient();

        public void Register(IPlcClient client) { }

        public bool Unregister(string name) => false;

        public IPlcClient Get(string name) => client;

        public IPlcClient? GetOrDefault(string name) => client;

        public IReadOnlyDictionary<string, IPlcClient> GetAll() =>
            new Dictionary<string, IPlcClient>(StringComparer.OrdinalIgnoreCase) { [client.Name] = client };

        public Task ConnectAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DisconnectAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>最小假档案管理器：本组用例一律走「无档案工位」分支，除 GetProfile 外不被调用。</summary>
    private sealed class FakeProfileManager : IProfileManager
    {
        // 显式空访问器：本用例组不订阅档案变更事件（避免 CS0067 未使用事件告警）
        public event EventHandler? ProfilesChanged { add { } remove { } }

        public string ProfilesDirectory => Path.Combine(Path.GetTempPath(), "VpScopeTests");

        public TestProfile? GetProfile(string name) => null;

        public IReadOnlyList<string> GetAllProfileNames() => [];

        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) => [];

        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) => [];

        public void SaveProfile(TestProfile profile) { }

        public TestProfile Create(string moduleId, string name) => new();

        public bool DeleteProfile(string name) => false;

        public bool Exists(string name) => false;

        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => [];

        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) { }
    }

    /// <summary>
    /// Python 算子不可用替身：AddVirtualPositionSystem() 内的内置工具「拐点检测」经
    /// IThresholdSeparator → IPythonOperatorRunner → IConfigManager 取真实配置，
    /// 而本组用例只考察「工位状态入容器」的装配面，不需要整套 App 组合根。
    /// 该注册须早于 AddVirtualPositionSystem()（其内部用 TryAdd 语义），据此挡住真实实现，
    /// IsAvailable=false 时分离器返回 null、拐点走默认 Otsu，与现场未配置 PythonPath 的行为一致。
    /// </summary>
    private sealed class UnavailablePythonOperatorRunner : IPythonOperatorRunner
    {
        public bool IsAvailable => false;

        public PythonOperationResult<T> Execute<T>(string scriptFileName, string functionName, object payload, CancellationToken cancellationToken = default)
            => PythonOperationResult<T>.Fail("单测环境不提供 Python 运行时");
    }

    /// <summary>工位状态容器里可被释放的探针服务（验证「状态随工位生命周期一并释放」）。</summary>
    private sealed class DisposableProbe : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    /// <summary>
    /// 组装「根容器」：与现场一致地注册虚位系统基础设施（含工厂单例），
    /// 但用假 PLC/档案管理器覆盖真实实现，避免触碰网络与磁盘。
    /// </summary>
    private static ServiceProvider BuildRoot()
    {
        ServiceCollection services = new();
        // 先登记不可用的 Python 算子替身，避免内置工具链把 IConfigManager（真实配置文件读写）拉进单测
        services.AddSingleton<IPythonOperatorRunner, UnavailablePythonOperatorRunner>();
        // G5-2（C1）：采集器/PLC 管理器降级为统一注册表的只读视图，其构造依赖 IHardwareRegistry，
        // 故此处须先注册注册表实例（AddDataAcquisition/AddPlcCommunication 只登记视图、不含注册表）。
        services.AddSingleton<IHardwareRegistry, HardwareRegistry>();
        // G6-8（B1）：共享基础设施已上移到宿主 AddModuleInfrastructure，本用例按现场口径自行注册这 6 项，
        // 再调 AddVirtualPositionSystem（现仅登记本模块自有的工厂单例）。
        services.AddDataAcquisition();
        services.AddPlcCommunication();
        services.AddFiniteStateMachine();
        services.AddDataProcessing();
        services.AddBuiltinDataProcessingTools();
        services.AddProfileSystem();
        services.AddVirtualPositionSystem();
        services.AddSingleton<IPlcManager, FakePlcManager>();
        services.AddSingleton<IProfileManager>(new FakeProfileManager());
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// 复刻描述符注册段对工位服务集合的登记（本工程不引用 UI 工程，依 R1 各自成文）：
    /// 把工位上下文登记为工位状态容器的 Scoped 服务，工厂在闭包中捕获根服务源解析单例。
    /// </summary>
    private static void RegisterStationContext(
        IServiceCollection stationServices,
        IServiceProvider rootServices,
        string stationName,
        int stationNumber)
    {
        stationServices.AddScoped(_ =>
            rootServices.GetRequiredService<VirtualPositionStateMachineFactory>().CreateStationContext(
                stationName,
                stationNumber,
                profileName: null,
                collectorBinding: null,
                plcClientName: null));
    }

    [Fact]
    public void StationContext_EachStationContainerGetsOwnInstance_NoCrossTalk()
    {
        using ServiceProvider root = BuildRoot();

        ServiceCollection servicesA = new();
        ServiceCollection servicesB = new();
        RegisterStationContext(servicesA, root, "工位A", 1);
        RegisterStationContext(servicesB, root, "工位B", 2);

        using ServiceProvider containerA = servicesA.BuildServiceProvider();
        using ServiceProvider containerB = servicesB.BuildServiceProvider();

        VirtualPositionContext a = containerA.GetRequiredService<VirtualPositionContext>();
        VirtualPositionContext b = containerB.GetRequiredService<VirtualPositionContext>();

        Assert.NotSame(a, b);
        Assert.Equal("工位A", a.StationName);
        Assert.Equal(1, a.StationNumber);
        Assert.Equal("工位B", b.StationName);
        Assert.Equal(2, b.StationNumber);
    }

    [Fact]
    public void StationContext_SameContainerResolvesSameInstance()
    {
        using ServiceProvider root = BuildRoot();

        ServiceCollection stationServices = new();
        RegisterStationContext(stationServices, root, "工位A", 1);

        using ServiceProvider containerA = stationServices.BuildServiceProvider();

        Assert.Same(
            containerA.GetRequiredService<VirtualPositionContext>(),
            containerA.GetRequiredService<VirtualPositionContext>());
    }

    [Fact]
    public void StationContainer_HoldsOnlyStationOwnedServices()
    {
        using ServiceProvider root = BuildRoot();

        ServiceCollection stationServices = new();
        RegisterStationContext(stationServices, root, "工位A", 1);

        using ServiceProvider containerA = stationServices.BuildServiceProvider();

        // 根单例不由工位状态容器代管：上下文工厂在闭包里经根服务源解析它，
        // 因此容器本身不含该注册——这保证容器 Dispose 不会释放根单例。
        Assert.Throws<InvalidOperationException>(
            () => containerA.GetRequiredService<VirtualPositionStateMachineFactory>());
    }

    [Fact]
    public void StationContext_IsTheStationRuntime_AndNotYetMachineAttached()
    {
        using ServiceProvider root = BuildRoot();

        ServiceCollection stationServices = new();
        RegisterStationContext(stationServices, root, "工位A", 1);

        using ServiceProvider containerA = stationServices.BuildServiceProvider();
        IStationRuntime runtime = containerA.GetRequiredService<VirtualPositionContext>();

        Assert.Equal(VirtualPositionContext.ModuleIdValue, runtime.ModuleId);
        Assert.Equal("工位A", runtime.StationName);
        // 无档案工位：档案为空；上下文由注册段产出，状态机要到解析段 CreateMachine 才挂接
        Assert.Null(runtime.Profile);
        Assert.Null(((VirtualPositionContext)runtime).Machine);
    }

    [Fact]
    public void CreateMachine_AttachesStateMachineToContextAndRegistersIt()
    {
        using ServiceProvider root = BuildRoot();

        ServiceCollection stationServices = new();
        RegisterStationContext(stationServices, root, "工位A", 1);

        using ServiceProvider containerA = stationServices.BuildServiceProvider();
        VirtualPositionContext context = containerA.GetRequiredService<VirtualPositionContext>();

        IStateMachine machine = root.GetRequiredService<VirtualPositionStateMachineFactory>().CreateMachine(context);

        // 拆开两步后，状态机仍经 AttachMachine 挂回上下文（运行时语义与旧一步式入口一致）
        Assert.Same(machine, context.Machine);
        Assert.Equal("工位A", machine.Name);
        // 状态机仍注册到全局单例管理器（按工位名）：StationManager 启动工位时靠它按名解析
        Assert.Same(machine, root.GetRequiredService<IStateMachineManager>().Get("工位A"));
    }

    [Fact]
    public void StationContainer_Dispose_ReleasesStationOwnedServices()
    {
        ServiceCollection stationServices = new();
        // 用【类型】注册而非实例注册：只有容器自己创建的服务才归容器释放
        //（工位上下文正是经 AddScoped 工厂产出，故同属此类）
        stationServices.AddScoped<DisposableProbe>();

        ServiceProvider container = stationServices.BuildServiceProvider();
        DisposableProbe probe = container.GetRequiredService<DisposableProbe>();

        container.Dispose();

        // 工位状态容器释放即回收本工位专属服务（G7-7「状态随工位生命周期释放」的落点）
        Assert.True(probe.Disposed);
    }

    [Fact]
    public void CreateStationContext_RejectsEmptyStationName()
    {
        using ServiceProvider root = BuildRoot();
        VirtualPositionStateMachineFactory factory = root.GetRequiredService<VirtualPositionStateMachineFactory>();

        Assert.Throws<ArgumentException>(() => factory.CreateStationContext(string.Empty, 1, null));
    }
}
