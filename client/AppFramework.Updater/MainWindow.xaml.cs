using System.Windows;
using System.Windows.Media;
using AppFramework.Updater.Engine;

namespace AppFramework.Updater;

/// <summary>
/// 更新器无边框提示窗：呈现进度与阶段文案；成功时定格文案后自关（应用已由引擎拉起），
/// 失败时保留窗口 + 失败原因 + 日志路径，必须操作者手动点「关闭」才结束进程。
/// 外观以浅色主题字面色固化，与本体卡片风格一致；不随用户换肤变化（保持轻量、无主题依赖）。
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>失败态标题/正文用的危险色，与本体 DangerColor #FF4D4F 同值（此处引不了主题字典）。</summary>
    private static readonly SolidColorBrush DangerForeground = CreateDangerForeground();

    private int _exitCode;

    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>引擎经 <see cref="Progress{T}"/> 在 UI 线程回灌进度：刷新状态文案、进度条与百分比。internal：参数类型 <see cref="UpdaterProgress"/> 为程序集内类型。</summary>
    internal void ApplyProgress(UpdaterProgress progress)
    {
        StatusText.Text = progress.Message;
        DeterminateBar.Value = progress.Percent;
        PercentText.Text = $"{progress.Percent}%";
    }

    /// <summary>
    /// 编排结束。成功：条与百分比补到 100%，短暂停留后带码结束进程（应用已由引擎拉起，本窗使命完成）。
    /// 失败：不自动关窗——引擎仍会拉起旧版本应用，若提示窗一闪而过，操作者会把“没更上”当成“已经更新过了”
    /// （现场版本号原样不动就是这么被漏掉的）。故把原因与日志路径亮出来，出口只剩手动「关闭」。
    /// </summary>
    internal void Finish(UpdaterRunResult result)
    {
        _exitCode = result.ExitCode;

        if (result.ExitCode == UpdaterConstants.ExitSuccess)
        {
            DeterminateBar.Value = 100;
            PercentText.Text = "100%";
            StatusText.Text = "更新完成，正在启动应用…";
            Task.Delay(900).ContinueWith(_ =>
                Dispatcher.Invoke(() => Application.Current.Shutdown(UpdaterConstants.ExitSuccess)));
            return;
        }

        bool rolledBack = result.ExitCode == UpdaterConstants.ExitRolledBack;
        HeaderText.Text = "更新未完成";
        HeaderText.Foreground = DangerForeground;
        StatusText.Text = rolledBack
            ? "更新失败，已恢复旧版本并启动原版本应用。"
            : "更新失败，未改动任何文件，已启动原版本应用。";
        PercentText.Text = "未完成";
        // 停在失败处的进度条压暗：条上的扫过闪光由 ProgressBar 基类持续驱动，不压暗会看着像“还在忙”。
        DeterminateBar.Opacity = 0.35;

        FailureText.Text = string.IsNullOrWhiteSpace(result.FailureMessage)
            ? "请查看更新日志了解具体原因。"
            : $"原因：{result.FailureMessage}";
        FailureHintText.Text = $"日志：{result.LogPath}";
        FailurePanel.Visibility = Visibility.Visible;
        Activate();
    }

    /// <summary>失败态唯一出口：由操作者确认后再结束更新器进程（退出码原样带给调用方/日志核对）。</summary>
    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
        => Application.Current.Shutdown(_exitCode);

    /// <summary>
    /// 无边框窗拖动：按住卡片空白处移动窗口（仿闪屏/授权窗）。
    /// 「关闭」按钮自己吃掉左键事件不会走到这里；拖动只应在鼠标按下态发起，极端竞态下忽略。
    /// </summary>
    private void OnCardMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left
            || e.ButtonState != System.Windows.Input.MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 左键已抬起：忽略
        }
    }

    private static SolidColorBrush CreateDangerForeground()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x4F));
        brush.Freeze();
        return brush;
    }
}
