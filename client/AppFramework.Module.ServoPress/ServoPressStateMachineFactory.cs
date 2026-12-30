// ============================================================================
//  文件：ServoPressStateMachineFactory.cs
//  说明：伺服压机状态机工厂。按工位创建状态机实例：
//        加载档案 → 构建工位上下文（解析工位绑定的 PLC + 装载地址权限表）
//        → 装配 5 状态与 8 条转换 → 注册到状态机管理器。
//        上下文构造与状态机组装拆为两个方法（与 TorqueTest/Hipot 同构），
//        使上下文可由编排层每工位 DI 容器以 Scoped 服务登记并解析。
// ============================================================================

using AppFramework.Core.Config.Service;
using AppFramework.Data.Processing.Engine;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.States;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.ServoPress;

/// <summary>
/// 伺服压机状态机工厂（每工位一台独立状态机，数据天然隔离）。
/// 状态流转：Wait → ScanCheck → Download → Running → Completed → Wait；
/// 异常路径：ScanCheck → Wait（条码不合规/超时/清空）；
/// Download → Wait（PLC 未连接/无步序/下发关键失败）；
/// Running → Wait（通讯中断）；Completed → Wait（清码复位，不自动复位）。
/// </summary>
public sealed class ServoPressStateMachineFactory
{
    private readonly IProfileManager _profileManager;
    private readonly IStateMachineManager _stateMachineManager;
    private readonly IPlcManager _plcManager;
    private readonly IConfigManager _configManager;
    private readonly IHardwareRegistry _hardwareRegistry;
    private readonly IScanExternalValidation? _externalValidation;
    private readonly IRetestLimitGate? _retestLimitGate;
    private readonly ProcessingGraphEngine? _graphEngine;

    /// <param name="profileManager">测试档案管理器</param>
    /// <param name="stateMachineManager">状态机管理器</param>
    /// <param name="plcManager">PLC 管理器（按工位绑定的连接名解析客户端）</param>
    /// <param name="configManager">配置管理器（读工位设备级设置段 ModuleSectionJson）</param>
    /// <param name="hardwareRegistry">统一硬件注册表（按名解析伺服压机实例，压机专用传输的唯一来源；与 Hipot/内阻工厂同构）</param>
    /// <param name="externalValidation">外部准入校验（null = 未接入集成层，仅本地档案规则校验）</param>
    public ServoPressStateMachineFactory(
        IProfileManager profileManager,
        IStateMachineManager stateMachineManager,
        IPlcManager plcManager,
        IConfigManager configManager,
        IHardwareRegistry hardwareRegistry,
        IScanExternalValidation? externalValidation = null,
        IRetestLimitGate? retestLimitGate = null,
        ProcessingGraphEngine? graphEngine = null)
    {
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _stateMachineManager = stateMachineManager ?? throw new ArgumentNullException(nameof(stateMachineManager));
        _plcManager = plcManager ?? throw new ArgumentNullException(nameof(plcManager));
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _hardwareRegistry = hardwareRegistry ?? throw new ArgumentNullException(nameof(hardwareRegistry));
        _externalValidation = externalValidation;
        _retestLimitGate = retestLimitGate;
        _graphEngine = graphEngine;
    }

    /// <summary>
    /// 创建工位上下文（不建状态机）：加载测试档案 → 解析绑定 PLC → 装地址权限表。
    /// 档案允许为空（无档案工位：条码规则空 = 放行，失败在参数下发前置校验拦截）。
    /// </summary>
    /// <param name="stationName">工位名称（状态机名称，管理器内唯一）</param>
    /// <param name="stationNumber">工位号（从 1 开始）</param>
    /// <param name="profileName">测试档案名称；空或不存在时创建无档案工位（Profile 为 null）</param>
    /// <param name="plcClientName">工位绑定的 PLC 连接名称（空 = 回退首个 PLC）</param>
    /// <param name="servoPressName">工位绑定的伺服压机实例名（空 = 未绑定，回退 PLC 路径）</param>
    /// <returns>工位上下文（尚未挂状态机）</returns>
    public ServoPressContext CreateStationContext(
        string stationName,
        int stationNumber,
        string? profileName,
        string? plcClientName,
        string? servoPressName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationName);

        TestProfile? profile = string.IsNullOrWhiteSpace(profileName)
            ? null
            : _profileManager.GetProfile(profileName);

        ServoPressContext context = new(
            stationNumber,
            stationName,
            profileName ?? string.Empty,
            plcClientName,
            servoPressName,
            _plcManager,
            _configManager,
            _hardwareRegistry)
        {
            Profile = profile,
            ExternalValidation = _externalValidation,
            RetestLimitGate = _retestLimitGate,
            GraphEngine = _graphEngine,
        };

        // 装地址权限表：模块声明的读写白名单（表外地址由网关默认放行，保留调试入口）
        context.AddressTable = ServoPressPlcAddressTable.Create(stationNumber);
        return context;
    }

    /// <summary>
    /// 为已建好的工位上下文装配状态机（5 状态 + 8 条转换）并注册到状态机管理器。
    /// 返回实例尚未启动，由 <see cref="IStateMachineManager.StartAllAsync"/> 或
    /// 单独 <see cref="IStateMachine.StartAsync"/> 以 <see cref="ServoPressStates.Wait"/> 为初始状态启动。
    /// </summary>
    /// <param name="context">本工位上下文（由 <see cref="CreateStationContext"/> 产出）</param>
    /// <returns>已注册的状态机实例</returns>
    public IStateMachine CreateMachine(ServoPressContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string stationName = context.StationName;

        IStateMachine machine = StateMachineBuilder.Create(stationName)
            .AddState(new WaitState(context))
            .AddState(new ScanCheckState(context))
            .AddState(new DownloadState(context))
            .AddState(new RunningState(context))
            .AddState(new CompletedState(context))
            // 主流程
            .AddTransition("Wait.Start", ServoPressStates.Wait, ServoPressStates.ScanCheck, ServoPressEvents.Start)
            .AddTransition("ScanCheck.Verified", ServoPressStates.ScanCheck, ServoPressStates.Download, ServoPressEvents.ScanVerified)
            .AddTransition("Download.Completed", ServoPressStates.Download, ServoPressStates.Running, ServoPressEvents.Downloaded)
            .AddTransition("Running.Completed", ServoPressStates.Running, ServoPressStates.Completed, ServoPressEvents.RunCompleted)
            // 回退/复位路径
            .AddTransition("ScanCheck.Invalid", ServoPressStates.ScanCheck, ServoPressStates.Wait, ServoPressEvents.ScanInvalid)
            .AddTransition("ScanCheck.Reset", ServoPressStates.ScanCheck, ServoPressStates.Wait, ServoPressEvents.Reset)
            .AddTransition("Download.Failed", ServoPressStates.Download, ServoPressStates.Wait, ServoPressEvents.DownloadFailed)
            .AddTransition("Running.Reset", ServoPressStates.Running, ServoPressStates.Wait, ServoPressEvents.Reset)
            .AddTransition("Running.PlcLost", ServoPressStates.Running, ServoPressStates.Wait, ServoPressEvents.PlcLost)
            .AddTransition("Completed.Reset", ServoPressStates.Completed, ServoPressStates.Wait, ServoPressEvents.Reset)
            .Build();

        context.AttachMachine(machine);
        _stateMachineManager.Register(machine);
        return machine;
    }
}
