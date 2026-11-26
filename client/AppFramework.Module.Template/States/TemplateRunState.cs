// ============================================================================
//  文件：TemplateRunState.cs
//  说明：状态机「状态」骨架样例（实现 IState）：进入 / 驻留 / 退出三段，含驻留循环 +
//        取消令牌标准写法。参照样板 AppFramework.Module.TorqueTest\States\RunPositiveState。
//        复合工位（如按键）可另建子状态集合，由模块内部多状态机承载。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.Template.States
{
    /// <summary>
    /// 模板「运行」状态骨架（实现 <see cref="IState"/>）。
    /// </summary>
    public sealed class TemplateRunState : IState
    {
        /// <inheritdoc />
        public string Name => "TemplateRun";

        /// <inheritdoc />
        public Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        {
            // TODO: 进入状态时的初始化（下发运动/采集指令、复位本轮数据）
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        {
            // TODO: 状态驻留行为 —— 标准写法：轮询循环 + 取消令牌 + 完成/异常时触发事件切换下一状态。
            // while (!cancellationToken.IsCancellationRequested)
            // {
            //     ...采样/判定...
            //     await Task.Delay(20, cancellationToken);
            // }
            await Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        {
            // TODO: 离开状态前的收尾（停止运动、清标志位）
            return Task.CompletedTask;
        }
    }
}
