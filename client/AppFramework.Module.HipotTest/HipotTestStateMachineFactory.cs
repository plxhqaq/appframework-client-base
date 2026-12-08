// ============================================================================
//  文件：HipotTestStateMachineFactory.cs
//  说明：绝缘耐压测试状态机工厂。按工位创建状态机实例：
//        加载档案 → 构建工位上下文（传入工位绑定仪器名与硬件注册表供解析 TH9110 仪表）
//        → 装配 4 状态与 7 条转换 → 注册到状态机管理器。
//        上下文构造与状态机组装拆为两个方法（与 TorqueTest 同构），
//        使上下文可由编排层每工位 DI 容器以 Scoped 服务登记并解析。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.Manager;
using AppFramework.Module.HipotTest.States;
using AppFramework.Module.Integration;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.HipotTest;

/// <summary>
/// 绝缘耐压测试状态机工厂。为每个工位创建独立的状态机实例（数据天然隔离）。
/// 状态流转：Wait → ScanCheck → Testing → Completed → Wait；
/// 异常路径：ScanCheck → Wait（条码不合规/超时/清空）；
/// Testing → Wait（仪器缺失/未连接/非总线模式/触发失败/无结果回退）。
/// 入口约束：现场无 PLC，条码校验通过即自动进测试（无等 PLC 采集标志闸门）；
/// Completed 为结果驻留态，待清码（Reset）回待机，不自动复位。
/// </summary>
public sealed class HipotTestStateMachineFactory
{
    private readonly IProfileManager _profileManager;
    private readonly IStateMachineManager _stateMachineManager;
    private readonly IHardwareRegistry _hardwareRegistry;
    private readonly IScanExternalValidation? _externalValidation;
    private readonly IRetestLimitGate? _retestLimitGate;

    /// <param name="profileManager">测试档案管理器</param>
    /// <param name="stateMachineManager">状态机管理器</param>
    /// <param name="hardwareRegistry">硬件注册表（工位上下文按类别与 TypeId 解析 TH9110 仪表）</param>
    /// <param name="externalValidation">外部准入校验（null = 未接入集成层，仅本地档案规则校验）</param>
    public HipotTestStateMachineFactory(
        IProfileManager profileManager,
        IStateMachineManager stateMachineManager,
        IHardwareRegistry hardwareRegistry,
        IScanExternalValidation? externalValidation = null,
        IRetestLimitGate? retestLimitGate = null)
    {
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _stateMachineManager = stateMachineManager ?? throw new ArgumentNullException(nameof(stateMachineManager));
        _hardwareRegistry = hardwareRegistry ?? throw new ArgumentNullException(nameof(hardwareRegistry));
        _externalValidation = externalValidation;
        _retestLimitGate = retestLimitGate;
    }

    /// <summary>
    /// 创建工位上下文（不建状态机）：加载测试档案 → 构建上下文
    /// （仪表在测试启动时按硬件注册表实时解析，不在建上下文时绑定）。
    /// 档案允许为空（无档案工位：条码规则空=放行，超时取默认值）。
    /// 由描述符登记为每工位状态容器的 Scoped 服务，使「每工位一份的状态」随工位生命周期激活与释放。
    /// </summary>
    /// <param name="stationName">工位名称（状态机名称，管理器内唯一）</param>
    /// <param name="stationNumber">工位号（从 1 开始）</param>
    /// <param name="profileName">测试档案名称；空或不存在时创建无档案工位（Profile 为 null）</param>
    /// <param name="instrumentName">工位绑定的仪器实例名（可空 = 未绑定，解析时回退首台 TH9110）</param>
    /// <returns>工位上下文（尚未挂状态机）</returns>
    public HipotTestContext CreateStationContext(
        string stationName,
        int stationNumber,
        string? profileName,
        string? instrumentName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationName);

        // 加载测试档案（空名或不存在 → 无档案工位，Profile 保持 null）
        TestProfile? profile = string.IsNullOrWhiteSpace(profileName)
            ? null
            : _profileManager.GetProfile(profileName);

        return new HipotTestContext(stationNumber, stationName, profileName ?? string.Empty, instrumentName ?? string.Empty, _hardwareRegistry)
        {
            Profile = profile,
            ExternalValidation = _externalValidation,
            RetestLimitGate = _retestLimitGate,
        };
    }

    /// <summary>
    /// 为已建好的工位上下文装配状态机（4 状态 + 7 条转换）并注册到状态机管理器。
    /// 返回的实例尚未启动，统一由 <see cref="IStateMachineManager.StartAllAsync"/> 或
    /// 单独 <see cref="IStateMachine.StartAsync"/> 以 <see cref="HipotTestStates.Wait"/> 为初始状态启动。
    /// </summary>
    /// <param name="context">本工位上下文（由 <see cref="CreateStationContext"/> 产出）</param>
    /// <returns>已注册的状态机实例</returns>
    public IStateMachine CreateMachine(HipotTestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string stationName = context.StationName;

        // 装配状态机：4 状态 + 7 条转换
        IStateMachine machine = StateMachineBuilder.Create(stationName)
            .AddState(new WaitState(context))
            .AddState(new ScanCheckState(context))
            .AddState(new TestingState(context))
            .AddState(new CompletedState(context))
            // 主流程（现场无 PLC：校验通过直接进测试，无等 PLC 采集标志闸门）
            .AddTransition("Wait.Start", HipotTestStates.Wait, HipotTestStates.ScanCheck, HipotTestEvents.Start)
            .AddTransition("ScanCheck.Verified", HipotTestStates.ScanCheck, HipotTestStates.Testing, HipotTestEvents.ScanVerified)
            .AddTransition("ScanCheck.Invalid", HipotTestStates.ScanCheck, HipotTestStates.Wait, HipotTestEvents.ScanInvalid)
            .AddTransition("ScanCheck.Reset", HipotTestStates.ScanCheck, HipotTestStates.Wait, HipotTestEvents.Reset)
            .AddTransition("Testing.Completed", HipotTestStates.Testing, HipotTestStates.Completed, HipotTestEvents.TestCompleted)
            // 回退/复位路径：Testing 回退为仪器缺失/未连接/非总线模式/触发失败/无结果等设备故障；
            // Completed 为结果驻留态，待清码回待机（不自动复位）
            .AddTransition("Testing.Reset", HipotTestStates.Testing, HipotTestStates.Wait, HipotTestEvents.Reset)
            .AddTransition("Completed.Reset", HipotTestStates.Completed, HipotTestStates.Wait, HipotTestEvents.Reset)
            .Build();

        // 绑定状态机引用（状态类借此触发转换事件）并注册管理器
        context.AttachMachine(machine);
        _stateMachineManager.Register(machine);
        return machine;
    }
}
