namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 应用内提示通道。实现方只负责"怎么显示"，不判断线程、不判空 ——
    /// 这两件事统一收在 <see cref="AppMessage"/> 门面里，实现方被调用时已在 UI 线程且消息非空。
    /// </summary>
    public interface IAppMessageChannel
    {
        /// <summary>
        /// 显示一条提示。
        /// </summary>
        /// <param name="level">提示级别</param>
        /// <param name="message">提示文本（保证非空白）</param>
        /// <param name="global">true = 全局通知区（主窗口之外也能看到），false = 页面内通知区</param>
        void Show(AppMessageLevel level, string message, bool global);
    }
}
