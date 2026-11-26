namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// <see cref="INotificationService"/> 的默认实现：纯转发到静态 <see cref="AppMessage"/>／<see cref="NotificationManager"/> 门面。
    /// 通道切换、UI 线程编组、空消息丢弃与卡片去重/粘滞等逻辑仍单点保留在静态侧，故与直接调用静态门面行为一致。
    /// DI 以单例发放即可（无内部状态，转发幂等）。
    /// </summary>
    public sealed class NotificationService : INotificationService
    {
        public void Info(string message) => AppMessage.Info(message);

        public void Success(string message) => AppMessage.Success(message);

        public void Warning(string message) => AppMessage.Warning(message);

        public void Error(string message) => AppMessage.Error(message);

        public void WarningGlobal(string message) => AppMessage.WarningGlobal(message);

        public void RaiseCard(string key, AppMessageLevel level, string title, string message, bool ack, bool sticky = false)
            => NotificationManager.RaiseCard(key, level, title, message, ack, sticky);
    }
}
