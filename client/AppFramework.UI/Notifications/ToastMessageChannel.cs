using System.Windows;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 自建顶部提示通道：把消息交给 <see cref="ToastCenter"/>，由 <see cref="Controls.AppToastHost"/> 显示。
    ///
    /// 兜底策略：主窗未建或宿主控件未加载（登录前、启动早期、宿主所在页被卸载）时，
    /// 顶部没有可显示的地方，此时退回 Growl —— 提示"看不见"比"样式不统一"严重得多。
    /// </summary>
    public sealed class ToastMessageChannel : IAppMessageChannel
    {
        private readonly GrowlMessageChannel _fallback = new();

        /// <inheritdoc />
        public void Show(AppMessageLevel level, string message, bool global)
        {
            ToastCenter center = ToastCenter.Instance;

            bool hostUsable = center.IsHostReady
                && Application.Current?.MainWindow is { IsLoaded: true };

            if (!hostUsable)
            {
                _fallback.Show(level, message, global);
                return;
            }

            center.Show(level, message);
        }
    }
}
