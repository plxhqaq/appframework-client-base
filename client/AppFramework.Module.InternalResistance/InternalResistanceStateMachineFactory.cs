using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.Manager;
using AppFramework.Module.InternalResistance.States;
using AppFramework.Module.InternalResistance.Testing;
using AppFramework.Module.Integration;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.InternalResistance;

/// <summary>
/// 内腔电阻状态机工厂。按工位创建上下文与状态机实例：
/// 加载档案 → 构建工位上下文（含工位段解析与硬件注册表）→ 装配 2 状态与 2 条转换
/// （Wait ⇄ Testing）→ 注册到状态机管理器。上下文构造与状态机组装拆为两个方法，
/// 使上下文可由编排层每工位容器登记并解析（与 HipotTest/TorqueTest 同构）。
/// </summary>
public sealed class InternalResistanceStateMachineFactory(
    IProfileManager profileManager,
    IStateMachineManager stateMachineManager,
    IHardwareRegistry hardwareRegistry,
    InternalResistanceSubStationRunner runner,
    PreTestValidationPipeline? preTestValidation = null,
    IRetestLimitGate? retestLimitGate = null)
{
    /// <summary>创建工位上下文（不建状态机）；档案允许为空（无档案工位取默认段）。</summary>
    public InternalResistanceContext CreateStationContext(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        TestProfile? profile = string.IsNullOrWhiteSpace(request.ProfileName)
            ? null
            : profileManager.GetProfile(request.ProfileName);

        return new InternalResistanceContext(
            request.StationNumber,
            request.StationName,
            request.ProfileName,
            request.InstrumentName,
            request.PlcClientName,
            request.ModuleSectionJson,
            hardwareRegistry)
        {
            Profile = profile,
            Runner = runner,
            PreTestValidation = preTestValidation,
            RetestLimitGate = retestLimitGate
        };
    }

    /// <summary>
    /// 为已建好的工位上下文装配状态机并注册到状态机管理器。
    /// 返回的实例尚未启动，由 <see cref="IStateMachineManager.StartAllAsync"/> 或
    /// <see cref="IStateMachine.StartAsync"/> 以 <see cref="InternalResistanceStates.Wait"/> 为初始状态启动。
    /// </summary>
    public IStateMachine CreateMachine(InternalResistanceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        IStateMachine machine = StateMachineBuilder.Create(context.StationName)
            .AddState(new WaitState(context))
            .AddState(new TestingState(context))
            .AddTransition("Wait.Start", InternalResistanceStates.Wait, InternalResistanceStates.Testing, InternalResistanceEvents.Start)
            .AddTransition("Testing.Reset", InternalResistanceStates.Testing, InternalResistanceStates.Wait, InternalResistanceEvents.Reset)
            .Build();

        // 绑定状态机引用（状态类借此投递转换事件）并注册管理器
        context.AttachMachine(machine);
        stateMachineManager.Register(machine);
        return machine;
    }
}
