namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 应用内轻提示的可注入门面。让 ViewModel 依赖抽象而非静态 <see cref="AppMessage"/>，单测可注入假实现断言提示。
    ///
    /// 当前覆盖轻提示通道（信息/成功/警告/错误/全局警告）与右下角卡片；居中弹窗、权限解锁等能力待出现
    /// 可注入（DI-only）的消费方后再按需增补，以免铺出无消费方的空接口面。实现只做转发，通道选择、UI 线程编组、
    /// 空消息丢弃与卡片去重/粘滞仍由 <see cref="AppMessage"/>／<see cref="NotificationManager"/> 单点持有，
    /// 因此行为与直接调用静态门面逐字一致（不构成双实例风险：状态只在静态侧）。
    /// </summary>
    public interface INotificationService
    {
        /// <summary>普通信息提示</summary>
        void Info(string message);

        /// <summary>操作成功提示</summary>
        void Success(string message);

        /// <summary>可继续的警告提示</summary>
        void Warning(string message);

        /// <summary>操作失败提示</summary>
        void Error(string message);

        /// <summary>全局警告提示（落在应用外的全局通知区）</summary>
        void WarningGlobal(string message);

        /// <summary>
        /// 右下角卡片提示（转发 <see cref="NotificationManager.RaiseCard"/>）。<paramref name="key"/> 为去重主键
        /// （建议 业务前缀 + 工位/序列号）；<paramref name="ack"/> 为是否显示「确认」按钮；<paramref name="sticky"/> 为 true 时不自动关闭。
        /// </summary>
        void RaiseCard(string key, AppMessageLevel level, string title, string message, bool ack, bool sticky = false);
    }
}
