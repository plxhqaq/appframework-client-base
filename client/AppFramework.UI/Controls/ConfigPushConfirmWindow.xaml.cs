using System.Windows;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using HandyControl.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 「配置/档案下发确认」弹窗：用户主动点「确认覆盖」才应用，倒计时归零自动取消（安全侧：防止配置被误改）。
    /// <para>
    /// 供服务端经 SignalR 下发的 <see cref="Server.Shared.Hubs.ConfigPushCommand"/> 场景使用，经
    /// <see cref="Notifications.NotificationManager.ConfigPushConfirm"/> 统一弹出（线程编组 + 同键去重）。
    /// 窗口本身不做应用逻辑，只产出确认/取消结果。
    /// </para>
    /// </summary>
    public partial class ConfigPushConfirmWindow : AntWindow
    {
        private readonly DispatcherTimer? _timer;
        private int _remainingSeconds;

        /// <summary>用户点「确认覆盖」为 true；超时/取消/外力关闭保持 false（安全侧：不应用）。</summary>
        public bool Confirmed { get; private set; }

        /// <param name="kindDisplay">类型文本（"配置"/"档案"）</param>
        /// <param name="backupName">备份名称</param>
        /// <param name="sourceDevice">来源设备名</param>
        /// <param name="seconds">倒计时秒数（默认 60）</param>
        public ConfigPushConfirmWindow(string kindDisplay, string backupName, string? sourceDevice, int seconds)
        {
            InitializeComponent();

            TitleText.Text = Fallback(LanguageManager.Instance["CP_Title"], "服务端下发确认");

            string format = Fallback(LanguageManager.Instance["CP_Message"], "收到服务端下发的{0}：{1}");
            MessageText.Text = string.Format(format, kindDisplay, backupName);

            if (!string.IsNullOrWhiteSpace(sourceDevice))
            {
                string detailFormat = Fallback(LanguageManager.Instance["CP_Detail"], "来源设备：{0}");
                DetailText.Text = string.Format(detailFormat, sourceDevice);
            }
            else
            {
                DetailText.Visibility = Visibility.Collapsed;
            }

            OkButton.Content = Fallback(LanguageManager.Instance["CP_Btn_Confirm"], "确认覆盖");
            CancelButton.Content = Fallback(LanguageManager.Instance["CP_Btn_Cancel"], "取消");

            _remainingSeconds = Math.Max(1, seconds);
            CountdownText.Text = FormatCountdown(_remainingSeconds);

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
                    // 超时自动取消（安全侧：不应用）
                    StopTimer();
                    Confirmed = false;
                    Close();
                    return;
                }

                CountdownText.Text = FormatCountdown(_remainingSeconds);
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
            StopTimer();
            Confirmed = false;
            Close();
        }

        private void StopTimer()
        {
            _timer?.Stop();
        }

        private static string FormatCountdown(int seconds)
        {
            string format = Fallback(LanguageManager.Instance["CP_CountdownFormat"], "{0} 秒后自动取消");
            return string.Format(format, seconds);
        }

        /// <summary>本地化键缺失时兜底中文，绝不留空文本。</summary>
        private static string Fallback(string value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
