using System.Windows;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using HandyControl.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 「延时重启确认」弹窗：标题 + 正文 + 每秒更新的倒计时，超时视为确认（<see cref="Confirmed"/>=true 后由调用方执行重启），
    /// 「取消自动重启」则仅关窗不重启；「立即重启」跳过等待直接确认。
    /// <para>
    /// 供服务端下发重启（ST-13 RestartAfterApply / RestartCommand）场景使用，经
    /// <see cref="Notifications.NotificationManager.RestartCountdown"/> 统一弹出（线程编组 + 同键去重，
    /// 避免“下发自带重启”与“独立重启指令”两路各弹一窗）。窗口本身不做重启，只产出确认结果。
    /// </para>
    /// </summary>
    public partial class RestartCountdownWindow : AntWindow
    {
        private readonly DispatcherTimer? _timer;
        private int _remainingSeconds;

        /// <summary>倒计时归零或用户点「立即重启」即为 true；取消/外力关闭保持 false（安全侧：不重启）。</summary>
        public bool Confirmed { get; private set; }

        public RestartCountdownWindow(string? title, string message, int seconds)
        {
            InitializeComponent();

            TitleText.Text = string.IsNullOrWhiteSpace(title)
                ? Fallback(LanguageManager.Instance["RC_Title"], "需要重启")
                : title;
            MessageText.Text = message;

            OkButton.Content = Fallback(LanguageManager.Instance["RC_Btn_RestartNow"], "立即重启");
            CancelButton.Content = Fallback(LanguageManager.Instance["RC_Btn_CancelAuto"], "取消自动重启");

            // 归零前至少留 1 秒显示，避免“弹出即重启”没给取消机会
            _remainingSeconds = Math.Max(1, seconds);
            CountdownText.Text = Format(_remainingSeconds);

            if (Application.Current?.MainWindow is { } main && !ReferenceEquals(main, this))
            {
                Owner = main;
            }

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) =>
            {
                _remainingSeconds--;
                if (_remainingSeconds <= 0)
                {
                    StopTimer();
                    Confirmed = true;
                    Close();
                    return;
                }

                CountdownText.Text = Format(_remainingSeconds);
            };
            Loaded += (_, _) => _timer.Start();
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            StopTimer();
            Confirmed = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            // 只关窗：配置/档案已应用的事实不受影响，取消的仅是“自动重启”
            StopTimer();
            Confirmed = false;
            Close();
        }

        private void StopTimer()
        {
            _timer?.Stop();
        }

        private static string Format(int seconds)
        {
            string format = Fallback(LanguageManager.Instance["RC_CountdownFormat"], "{0} 秒后自动重启");
            return string.Format(format, seconds);
        }

        /// <summary>本地化键缺失时兜底中文，绝不留空文本（历史坑：NU/RC 键漏配 → 按钮/文案空白）。</summary>
        private static string Fallback(string value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
