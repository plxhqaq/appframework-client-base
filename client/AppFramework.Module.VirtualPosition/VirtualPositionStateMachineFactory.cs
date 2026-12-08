// ============================================================================
//  文件：VirtualPositionStateMachineFactory.cs
//  说明：虚位测试状态机工厂。按工位创建状态机实例：
//        加载档案 → 获取 PLC 客户端 → 构建工位上下文（按通道绑定订阅数据源）
//        → 装配 8 状态与 19 条转换 → 注册到状态机管理器。
//        G7-7 选项②（工位状态入 scope）：上下文构造与状态机组装拆为两个方法，
//        使上下文可由编排层每工位 DI scope 以 Scoped 服务登记并解析（见描述符
//        RegisterStationServices / CreateStationRuntime）。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Engine;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Module.VirtualPosition.States;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition;

/// <summary>
/// 虚位测试状态机工厂。为每个工位创建独立的状态机实例（数据天然隔离）。
/// 状态流转（三段）：Wait → SequenceCheck → StartZeroCheck → RunPositive（去程 Go）
/// → RunNegative（回程 Back）→ RunPositiveBack（二次去程 Go2）→ Completed → Wait；
/// 异常路径：Run* → Wait（停止）/ EmergencyStop → Wait。
/// </summary>
public sealed class VirtualPositionStateMachineFactory
{
    private readonly IDataCollectorManager _collectorManager;
    private readonly IEnumerable<ICollectorChannelSource> _channelSources;
    private readonly IPlcManager _plcManager;
    private readonly IProfileManager _profileManager;
    private readonly ProcessingGraphEngine _graphEngine;
    private readonly IStateMachineManager _stateMachineManager;
    private readonly IScanExternalValidation? _externalValidation;
    private readonly IRetestLimitGate? _retestLimitGate;

    /// <summary>工位状态机使用的 PLC 客户端名称</summary>
    public string PlcClientName { get; set; } = "ModbusTcpPlc";

    /// <summary>
    /// PLC 地址权限表工厂（配置驱动，按工位从 VirtualPositionAddressSettings 取址；
    /// null = 不安装读写网关）。描述符可经 AddressTableFactory 覆盖。
    /// </summary>
    public Func<int, IPlcAddressTable>? AddressTableFactory { get; set; } = VirtualPositionPlcAddressTable.Create;

    /// <summary>工厂构造（依赖采集器管理器/通道数据源/PLC 管理器/档案管理器/数据链引擎/状态机管理器）。</summary>
    /// <param name="externalValidation">外部准入校验（null = 未接入集成层，仅本地档案规则校验）</param>
    public VirtualPositionStateMachineFactory(
        IDataCollectorManager collectorManager,
        IEnumerable<ICollectorChannelSource> channelSources,
        IPlcManager plcManager,
        IProfileManager profileManager,
        ProcessingGraphEngine graphEngine,
        IStateMachineManager stateMachineManager,
        IScanExternalValidation? externalValidation = null,
        IRetestLimitGate? retestLimitGate = null)
    {
        _collectorManager = collectorManager ?? throw new ArgumentNullException(nameof(collectorManager));
        _channelSources = channelSources ?? throw new ArgumentNullException(nameof(channelSources));
        _plcManager = plcManager ?? throw new ArgumentNullException(nameof(plcManager));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _graphEngine = graphEngine ?? throw new ArgumentNullException(nameof(graphEngine));
        _stateMachineManager = stateMachineManager ?? throw new ArgumentNullException(nameof(stateMachineManager));
        _externalValidation = externalValidation;
        _retestLimitGate = retestLimitGate;
    }

    /// <summary>
    /// 创建工位上下文（不建状态机）：加载档案 → 获取 PLC 客户端 → 装配地址/地址权限表
    /// → 按通道绑定订阅数据源。档案允许为空（无档案工位）。
    /// 由描述符登记为每工位 scope 的 Scoped 服务，使「每工位一份的状态」随 scope 生命周期激活与释放。
    /// </summary>
    public VirtualPositionContext CreateStationContext(
        string stationName,
        int stationNumber,
        string? profileName,
        StationCollectorBinding? collectorBinding = null,
        string? plcClientName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationName);

        TestProfile? profile = string.IsNullOrWhiteSpace(profileName)
            ? null
            : _profileManager.GetProfile(profileName);

        IPlcClient plcClient = _plcManager.Get(plcClientName ?? PlcClientName);

        var context = new VirtualPositionContext(stationNumber, stationName, profileName ?? string.Empty, plcClient)
        {
            Profile = profile,
            Addresses = VirtualPositionPlcAddresses.CreateForStation(stationNumber),
            AddressTable = AddressTableFactory?.Invoke(stationNumber),
            ExternalValidation = _externalValidation,
            RetestLimitGate = _retestLimitGate,
        };

        if (collectorBinding is not null)
        {
            if (_collectorManager.GetCollector(collectorBinding.CollectorName) is null)
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_CollectorNotFound"], collectorBinding.CollectorName));
            }

            ICollectorChannelSource? source = _channelSources.FirstOrDefault(s =>
                string.Equals(s.TypeId, collectorBinding.CollectorTypeId, StringComparison.OrdinalIgnoreCase));
            if (source is null)
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_CollectorSourceMissing"], collectorBinding.CollectorTypeId));
            }

            context.EnsureSubscribed(source, collectorBinding);
        }

        return context;
    }

    /// <summary>
    /// 为已建好的工位上下文装配状态机（8 状态 + 19 转换）并注册到状态机管理器。返回实例尚未启动。
    /// 状态机仍注册到全局单例管理器（按工位名唯一）：本增量只把「工位上下文」迁入 scope，
    /// 注册表的 scope 隔离属后续（需先解决 <see cref="AppFramework.Service.Station.StationManager"/>
    /// 按名解析的跨 scope 可见性）。
    /// </summary>
    /// <param name="context">本工位上下文（由 <see cref="CreateStationContext"/> 产出；
    /// 如需附加配置（换算系数/保护阈值/地址覆盖等），在交本方法前直接写该上下文）</param>
    /// <returns>已注册的状态机实例</returns>
    public IStateMachine CreateMachine(VirtualPositionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string stationName = context.StationName;

        IStateMachine machine = StateMachineBuilder.Create(stationName)
            .AddState(new WaitState(context))
            .AddState(new SequenceCheckState(context))
            .AddState(new StartZeroCheckState(context))
            .AddState(new RunPositiveState(context))
            .AddState(new RunNegativeState(context))
            .AddState(new RunPositiveBackState(context))
            .AddState(new CompletedState(context, _profileManager, _graphEngine))
            .AddState(new EmergencyStopState(context))
            .AddTransition("Wait.Start", VirtualPositionStates.Wait, VirtualPositionStates.SequenceCheck, VirtualPositionEvents.Start)
            .AddTransition("SequenceCheck.Verified", VirtualPositionStates.SequenceCheck, VirtualPositionStates.StartZeroCheck, VirtualPositionEvents.BarcodeVerified)
            .AddTransition("SequenceCheck.Invalid", VirtualPositionStates.SequenceCheck, VirtualPositionStates.Wait, VirtualPositionEvents.BarcodeInvalid)
            .AddTransition("SequenceCheck.Reset", VirtualPositionStates.SequenceCheck, VirtualPositionStates.Wait, VirtualPositionEvents.Reset)
            .AddTransition("ZeroCheck.Reset", VirtualPositionStates.StartZeroCheck, VirtualPositionStates.Wait, VirtualPositionEvents.Reset)
            .AddTransition("ZeroCheck.Restart", VirtualPositionStates.StartZeroCheck, VirtualPositionStates.SequenceCheck, VirtualPositionEvents.Start)
            .AddTransition("ZeroCheck.Completed", VirtualPositionStates.StartZeroCheck, VirtualPositionStates.RunPositive, VirtualPositionEvents.ZeroCheckCompleted)
            .AddTransition("RunPositive.GoCompleted", VirtualPositionStates.RunPositive, VirtualPositionStates.RunNegative, VirtualPositionEvents.GoCompleted)
            .AddTransition("RunNegative.BackCompleted", VirtualPositionStates.RunNegative, VirtualPositionStates.RunPositiveBack, VirtualPositionEvents.BackCompleted)
            .AddTransition("RunPositiveBack.PositiveBackCompleted", VirtualPositionStates.RunPositiveBack, VirtualPositionStates.Completed, VirtualPositionEvents.PositiveBackCompleted)
            .AddTransition("Completed.Reset", VirtualPositionStates.Completed, VirtualPositionStates.Wait, VirtualPositionEvents.Reset)
            .AddTransition("ZeroCheck.StopRequested", VirtualPositionStates.StartZeroCheck, VirtualPositionStates.Wait, VirtualPositionEvents.StopRequested)
            .AddTransition("RunPositive.StopRequested", VirtualPositionStates.RunPositive, VirtualPositionStates.Wait, VirtualPositionEvents.StopRequested)
            .AddTransition("RunNegative.StopRequested", VirtualPositionStates.RunNegative, VirtualPositionStates.Wait, VirtualPositionEvents.StopRequested)
            .AddTransition("RunPositiveBack.StopRequested", VirtualPositionStates.RunPositiveBack, VirtualPositionStates.Wait, VirtualPositionEvents.StopRequested)
            .AddTransition("Wait.PlcGoStarted", VirtualPositionStates.Wait, VirtualPositionStates.RunPositive, VirtualPositionEvents.PlcGoStarted)
            .AddTransition("ZeroCheck.EmergencyStop", VirtualPositionStates.StartZeroCheck, VirtualPositionStates.EmergencyStop, VirtualPositionEvents.EmergencyStopRequested)
            .AddTransition("RunPositive.EmergencyStop", VirtualPositionStates.RunPositive, VirtualPositionStates.EmergencyStop, VirtualPositionEvents.EmergencyStopRequested)
            .AddTransition("RunNegative.EmergencyStop", VirtualPositionStates.RunNegative, VirtualPositionStates.EmergencyStop, VirtualPositionEvents.EmergencyStopRequested)
            .AddTransition("RunPositiveBack.EmergencyStop", VirtualPositionStates.RunPositiveBack, VirtualPositionStates.EmergencyStop, VirtualPositionEvents.EmergencyStopRequested)
            .AddTransition("EmergencyStop.Reset", VirtualPositionStates.EmergencyStop, VirtualPositionStates.Wait, VirtualPositionEvents.Reset)
            // 急停自动恢复：对齐旧程序 StateEmergencyStop.Execute（CollectFlag 非 0 即转 Stop，新架构 Stop 职责并入 Wait）
            .AddTransition("EmergencyStop.StopRequested", VirtualPositionStates.EmergencyStop, VirtualPositionStates.Wait, VirtualPositionEvents.StopRequested)
            .Build();

        context.AttachMachine(machine);
        _stateMachineManager.Register(machine);
        return machine;
    }
}
