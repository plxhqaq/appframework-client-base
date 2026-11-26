// ============================================================================
//  文件：ServoPressStateBase.cs
//  说明：伺服压机状态基类。共享工位上下文，默认空实现进入/退出钩子。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Module.ServoPress.Runtime;

namespace AppFramework.Module.ServoPress.States;

/// <summary>
/// 伺服压机状态基类。子类通过 <see cref="Context"/> 访问工位数据、采样器、
/// 参数下发器与事件触发。
/// </summary>
public abstract class ServoPressStateBase : IState
{
    /// <summary>工位上下文（与同工位各状态共享）</summary>
    protected readonly ServoPressContext Context;

    /// <param name="context">工位上下文</param>
    protected ServoPressStateBase(ServoPressContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public virtual Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public abstract Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
}
