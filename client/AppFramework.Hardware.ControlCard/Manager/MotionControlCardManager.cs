using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.ControlCard.Abstractions;
using AppFramework.Hardware.Manager;

namespace AppFramework.Hardware.ControlCard.Manager
{
    /// <summary>
    /// 运动控制卡管理器实现。
    /// 统一管理所有已注册控制卡的生命周期，支持按名称查找。线程安全。
    /// 同构管道由 <see cref="HardwareDeviceManager{TDevice}"/> 承载（G5-1）。
    /// </summary>
    public sealed class MotionControlCardManager : HardwareDeviceManager<IMotionControlCard>, IMotionControlCardManager, IDisposable
    {
        /// <inheritdoc />
        public void Register(IMotionControlCard card)
        {
            base.Register(card, duplicate => new InvalidOperationException(
                string.Format(LanguageManager.Instance["EXC_DuplicateControlCard"], duplicate.Name)));
        }

        /// <inheritdoc />
        public IMotionControlCard Get(string name)
        {
            return base.Get(name, missing => new KeyNotFoundException(
                string.Format(LanguageManager.Instance["EXC_ControlCardNotFound"], missing)));
        }

        /// <inheritdoc />
        public IMotionControlCard? GetOrDefault(string name) => base.GetOrDefault(name);

        /// <inheritdoc />
        public IReadOnlyDictionary<string, IMotionControlCard> GetAll() => base.GetAll();

        /// <inheritdoc />
        public Task ConnectAllAsync(CancellationToken cancellationToken = default) => base.ConnectAllAsync(cancellationToken);

        /// <inheritdoc />
        public Task DisconnectAllAsync(CancellationToken cancellationToken = default) => base.DisconnectAllAsync(cancellationToken);

        /// <inheritdoc />
        public void Dispose() => DisposeAll(disconnectBeforeDispose: false);

        /// <summary>控制卡连接判据覆盖为"自启动且非已连接"（保持改造前 <c>State != Connected</c> 的行为，并遵守 AutoStart）。</summary>
        protected override bool ShouldConnect(IMotionControlCard card)
            => card.AutoStart && card.State != HardwareConnectionState.Connected;

        /// <summary>控制卡断开判据覆盖为"仅已连接"（保持改造前 <c>State == Connected</c> 的行为，不含 Connecting）。</summary>
        protected override bool ShouldDisconnect(IMotionControlCard card) => card.State == HardwareConnectionState.Connected;
    }
}
