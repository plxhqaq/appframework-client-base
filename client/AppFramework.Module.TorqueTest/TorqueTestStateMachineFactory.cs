// ============================================================================
//  文件：TorqueTestStateMachineFactory.cs
//  说明：扭力测试状态机工厂。按工位创建状态机实例：
//        加载档案 → 获取 PLC 客户端 → 构建工位上下文（按通道绑定订阅数据源）
//        → 装配 7 状态与 16 条转换 → 注册到状态机管理器。
//        G7-7 选项②（工位状态入工位容器）：上下文构造与状态机组装拆为两个方法，
//        使上下文可由编排层每工位 DI 容器以 Scoped 服务登记并解析（见描述符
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
using AppFramework.Module.TorqueTest.Models;
using AppFramework.Module.TorqueTest.States;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.TorqueTest;

/// <summary>
/// 扭力测试状态机工厂。为每个工位创建独立的状态机实例（数据天然隔离）。
/// 状态流转：Wait → SequenceCheck → StartZeroCheck → RunPositive → RunNegative
/// → Completed → Wait；异常路径：Run* → Wait（停止）/ EmergencyStop → Wait。
/// 入口约束：SequenceCheck → StartZeroCheck 必须由 PLC 采集标志 11 驱动（闸门在 SequenceCheckState 内），
/// 上位机自主发起的 Start 只能推到校验阶段。
/// 注：不单设“已停止”状态——停止行为与待机一致（清输入面后等待 Start），原 Stop 靶位直达 Wait。
/// </summary>
public sealed class TorqueTestStateMachineFactory
{
    private readonly IDataCollectorManager _collectorManager;
    private readonly IEnumerable<ICollectorChannelSource> _channelSources;
    private readonly IPlcManager _plcManager;
    private readonly IProfileManager _profileManager;
    private readonly ProcessingGraphEngine _graphEngine;
    private readonly IStateMachineManager _stateMachineManager;
    private readonly IScanExternalValidation? _externalValidation;
    private readonly IRetestLimitGate? _retestLimitGate;

    /// <summary>工位状态机使用的 PLC 客户端名称（须与 AddModbusTcpPlcClient 配置的 Name 一致）</summary>
    public string PlcClientName { get; set; } = "ModbusTcpPlc";

    /// <summary>
    /// PLC 地址权限表工厂（模块侧固定声明，null = 不安装读写网关、行为与旧现场等价）。
    /// 默认按工位偏移生成扭力测试声明表；描述符可通过
    /// <see cref="Module.ITestModuleDescriptor.AddressTableFactory"/> 提供覆盖。
    /// </summary>
    public Func<int, IPlcAddressTable>? AddressTableFactory { get; set; } = TorqueTestPlcAddressTable.Create;

    /// <param name="collectorManager">采集器管理器（校验数据源采集器注册）</param>
    /// <param name="channelSources">采集器通道数据源集合（按工位绑定的插件类型解析）</param>
    /// <param name="plcManager">PLC 管理器</param>
    /// <param name="profileManager">测试档案管理器</param>
    /// <param name="graphEngine">数据链图执行引擎</param>
    /// <param name="stateMachineManager">状态机管理器</param>
    /// <param name="externalValidation">外部准入校验（null = 未接入集成层，仅本地档案规则校验）</param>
    public TorqueTestStateMachineFactory(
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
    /// → 按通道绑定订阅数据源。档案允许为空（无档案工位：图表正常显示，仅无测试项判定）。
    /// 由描述符登记为每工位状态容器的 Scoped 服务，使「每工位一份的状态」随工位生命周期激活与释放。
    /// </summary>
    /// <param name="stationName">工位名称（状态机名称，管理器内唯一）</param>
    /// <param name="stationNumber">工位号（从 1 开始，决定默认 PLC 地址偏移）</param>
    /// <param name="profileName">测试档案名称；空或不存在时创建无档案工位（Profile 为 null）</param>
    /// <param name="collectorBinding">工位↔采集器通道绑定（null = 不订阅采集数据）</param>
    /// <param name="plcClientName">PLC 客户端名称（null = 工厂默认 PlcClientName）</param>
    /// <returns>工位上下文（尚未挂状态机）</returns>
    public TorqueTestContext CreateStationContext(
        string stationName,
        int stationNumber,
        string? profileName,
        StationCollectorBinding? collectorBinding = null,
        string? plcClientName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationName);

        // 加载测试档案（空名或不存在 → 无档案工位，Profile 保持 null）
        TestProfile? profile = string.IsNullOrWhiteSpace(profileName)
            ? null
            : _profileManager.GetProfile(profileName);

        // 获取工位使用的 PLC 客户端（未指定名称 → 工厂默认）
        IPlcClient plcClient = _plcManager.Get(plcClientName ?? PlcClientName);

        // 构建工位上下文（默认地址按工位偏移规则生成；声明表非空时装入读写权限网关）
        var context = new TorqueTestContext(stationNumber, stationName, profileName ?? string.Empty, plcClient)
        {
            Profile = profile,
            Addresses = TorqueTestPlcAddresses.CreateForStation(stationNumber),
            AddressTable = AddressTableFactory?.Invoke(stationNumber),
            ExternalValidation = _externalValidation,
            RetestLimitGate = _retestLimitGate,
        };

        // 通道绑定非空时：校验采集器已注册 → 按插件类型匹配通道数据源 → 订阅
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

            // 订阅通道数据源（回调按收集阶段分流到 Go/Back 缓冲）
            context.EnsureSubscribed(source, collectorBinding);
        }

        return context;
    }

    /// <summary>
    /// 为已建好的工位上下文装配状态机（7 状态 + 16 条转换）并注册到状态机管理器。
    /// 返回的实例尚未启动，统一由 <see cref="IStateMachineManager.StartAllAsync"/> 或
    /// 单独 <see cref="IStateMachine.StartAsync"/> 以 <see cref="TorqueTestStates.Wait"/> 为初始状态启动。
    /// 状态机仍注册到全局单例管理器（按工位名唯一）：本增量只把「工位上下文」迁入工位状态容器，
    /// 注册表的 scope 隔离属后续增量（需先解决 StationManager 按名解析的跨 scope 可见性）。
    /// </summary>
    /// <param name="context">本工位上下文（由 <see cref="CreateStationContext"/> 产出；如需附加配置
    /// （换算系数/保护阈值/地址覆盖等），在交本方法前直接写该上下文）</param>
    /// <returns>已注册的状态机实例</returns>
    public IStateMachine CreateMachine(TorqueTestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string stationName = context.StationName;

        // 装配状态机：7 状态 + 16 条转换
        IStateMachine machine = StateMachineBuilder.Create(stationName)
            .AddState(new WaitState(context))
            .AddState(new SequenceCheckState(context))
            .AddState(new StartZeroCheckState(context))
            .AddState(new RunPositiveState(context))
            .AddState(new RunNegativeState(context))
            .AddState(new CompletedState(context, _profileManager, _graphEngine))
            .AddState(new EmergencyStopState(context))
            // 主流程（Verified 由 SequenceCheck 在校验通过且读到 PLC 采集标志 11 后才发出）
            .AddTransition("Wait.Start", TorqueTestStates.Wait, TorqueTestStates.SequenceCheck, TorqueTestEvents.Start)
            .AddTransition("SequenceCheck.Verified", TorqueTestStates.SequenceCheck, TorqueTestStates.StartZeroCheck, TorqueTestEvents.BarcodeVerified)
            .AddTransition("SequenceCheck.Invalid", TorqueTestStates.SequenceCheck, TorqueTestStates.Wait, TorqueTestEvents.BarcodeInvalid)
            .AddTransition("SequenceCheck.Reset", TorqueTestStates.SequenceCheck, TorqueTestStates.Wait, TorqueTestEvents.Reset)
            // 清零检查属锁窗（PLC 已驱动机构从零位到启始位）：以下两条转换仅作备用回退路径，
            // UI 发起的清空/重设序列号在上下文 IsInLockWindow 层层被拒绝，因而不会被触发
            .AddTransition("ZeroCheck.Reset", TorqueTestStates.StartZeroCheck, TorqueTestStates.Wait, TorqueTestEvents.Reset)
            .AddTransition("ZeroCheck.Restart", TorqueTestStates.StartZeroCheck, TorqueTestStates.SequenceCheck, TorqueTestEvents.Start)
            .AddTransition("ZeroCheck.Completed", TorqueTestStates.StartZeroCheck, TorqueTestStates.RunPositive, TorqueTestEvents.ZeroCheckCompleted)
            .AddTransition("RunPositive.GoCompleted", TorqueTestStates.RunPositive, TorqueTestStates.RunNegative, TorqueTestEvents.GoCompleted)
            .AddTransition("RunNegative.BackCompleted", TorqueTestStates.RunNegative, TorqueTestStates.Completed, TorqueTestEvents.BackCompleted)
            .AddTransition("Completed.Reset", TorqueTestStates.Completed, TorqueTestStates.Wait, TorqueTestEvents.Reset)
            // 停止路径：已停止状态与待机职责一致，取消独立 Stop 态，直达 Wait
            // （Wait 进入时执行原 Stop 态职责 StopCollection + 清错误/丢弃挂起条码，见 WaitState）
            .AddTransition("ZeroCheck.StopRequested", TorqueTestStates.StartZeroCheck, TorqueTestStates.Wait, TorqueTestEvents.StopRequested)
            .AddTransition("RunPositive.StopRequested", TorqueTestStates.RunPositive, TorqueTestStates.Wait, TorqueTestEvents.StopRequested)
            .AddTransition("RunNegative.StopRequested", TorqueTestStates.RunNegative, TorqueTestStates.Wait, TorqueTestEvents.StopRequested)
            // 待机轮询路径：PLC 已直接发起去程（对应旧 StateStop：CollectFlag==1 → RunStatePositive）
            .AddTransition("Wait.PlcGoStarted", TorqueTestStates.Wait, TorqueTestStates.RunPositive, TorqueTestEvents.PlcGoStarted)
            // 急停路径
            .AddTransition("ZeroCheck.EmergencyStop", TorqueTestStates.StartZeroCheck, TorqueTestStates.EmergencyStop, TorqueTestEvents.EmergencyStopRequested)
            .AddTransition("RunPositive.EmergencyStop", TorqueTestStates.RunPositive, TorqueTestStates.EmergencyStop, TorqueTestEvents.EmergencyStopRequested)
            .AddTransition("RunNegative.EmergencyStop", TorqueTestStates.RunNegative, TorqueTestStates.EmergencyStop, TorqueTestEvents.EmergencyStopRequested)
            .AddTransition("EmergencyStop.Reset", TorqueTestStates.EmergencyStop, TorqueTestStates.Wait, TorqueTestEvents.Reset)
            // 急停自动恢复：对齐旧程序 StateEmergencyStop.Execute（CollectFlag 非 0 即转 Stop，新架构 Stop 职责并入 Wait）
            .AddTransition("EmergencyStop.StopRequested", TorqueTestStates.EmergencyStop, TorqueTestStates.Wait, TorqueTestEvents.StopRequested)
            .Build();

        // 绑定状态机引用（状态类借此触发转换事件）并注册管理器
        context.AttachMachine(machine);
        _stateMachineManager.Register(machine);
        return machine;
    }
}
