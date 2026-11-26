using System.Windows;
using System.Windows.Threading;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 应用内提示的统一入口（静态门面）。全程序的提示只从这里出去，不再直调 Growl。
    ///
    /// 用法：与 HandyControl 的 Growl 同名 —— <c>AppMessage.Info/Success/Warning/Error/WarningGlobal</c>，
    /// 因此从 <c>Growl.Xxx(...)</c> 收口过来只换类名，不动调用形态与参数。
    ///
    /// 门面只做三件与通道无关的事，避免每个调用点各写一遍：
    /// 1）空消息直接丢弃（历史上出现过拼接后为空串导致空气泡）；
    /// 2）marshal 到 UI 线程（Growl 与顶部提示都要求 UI 线程访问，调用点里有大量后台回调）；
    /// 3）通道未装配时兜底成 Growl，绝不出现"点了没反应"。
    ///
    /// 【层级约定】本入口只供 ViewModel 与页面调用。Core / Hardware / Data.Processing 等工程不引用
    /// AppFramework.UI，也就编译不过去 —— 这层"引用不到"正是有意为之的架构护栏：
    /// 提示是表现层设施，服务层要上报结果请用各自的返回值/事件，别在这里发消息。
    /// </summary>
    public static class AppMessage
    {
        /// <summary>两个通道都是无状态单例：切换只是换个引用，不重复构造</summary>
        private static readonly GrowlMessageChannel GrowlChannel = new();

        private static readonly ToastMessageChannel ToastChannel = new();

        private static IAppMessageChannel? _channel;

        /// <summary>
        /// 当前通道。未显式装配（含设计时、单元测试）时为 Growl ——
        /// 保持收口前的行为，不会因为"忘了注册通道"而丢掉提示。
        /// </summary>
        public static IAppMessageChannel Channel
        {
            get => _channel ??= GrowlChannel;
            set => _channel = value ?? GrowlChannel;
        }

        /// <summary>按配置值切换通道（Growl / 自建顶部提示）</summary>
        public static void ApplyChannel(AppMessageChannelKind kind)
            => Channel = kind == AppMessageChannelKind.TopToast ? ToastChannel : GrowlChannel;

        /// <summary>
        /// 读 <see cref="SoftwareSettings.MessageChannel"/> 并应用。
        /// 启动时装配一次；软件设置页改动后由设置页直接调 <see cref="ApplyChannel"/> 即时生效。
        /// </summary>
        public static void ApplyChannelFromSettings()
            => ApplyChannel(ConfigManager.Instance.Get<SoftwareSettings>().MessageChannel);

        /// <summary>普通信息提示</summary>
        public static void Info(string message) => Show(AppMessageLevel.Info, message, false);

        /// <summary>操作成功提示</summary>
        public static void Success(string message) => Show(AppMessageLevel.Success, message, false);

        /// <summary>可继续的警告提示</summary>
        public static void Warning(string message) => Show(AppMessageLevel.Warning, message, false);

        /// <summary>操作失败提示</summary>
        public static void Error(string message) => Show(AppMessageLevel.Error, message, false);

        /// <summary>全局警告提示（Growl 通道下落在应用外的全局通知区；顶部提示通道同一条显示）</summary>
        public static void WarningGlobal(string message) => Show(AppMessageLevel.Warning, message, true);

        private static void Show(AppMessageLevel level, string message, bool global)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            IAppMessageChannel channel = Channel;

            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => channel.Show(level, message, global), DispatcherPriority.Normal);
                return;
            }

            channel.Show(level, message, global);
        }
    }
}
