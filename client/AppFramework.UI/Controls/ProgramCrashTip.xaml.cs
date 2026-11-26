using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Resources.StyleManager;
using HandyControl.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 崩溃提示窗口的按钮结果枚举
    /// </summary>
    public enum CrashTipResult
    {
        /// <summary>
        /// 无结果
        /// </summary>
        None,
        /// <summary>
        /// 重新启动按钮
        /// </summary>
        Restart,
        /// <summary>
        /// 关闭程序按钮
        /// </summary>
        Close
    }

    /// <summary>
    /// ProgramCrashTip.xaml 的交互逻辑
    /// </summary>
    public partial class ProgramCrashTip : BlurWindow
    {
        public bool? ReturnResult { get; private set; }

        /// <summary>
        /// 错误信息属性
        /// </summary>
        public string ErrorMessage
        {
            get { return ErrorInfoTextBox.Text; }
            set { ErrorInfoTextBox.Text = value; }
        }

        /// <summary>
        /// 默认构造函数
        /// </summary>
        public ProgramCrashTip()
        {
            InitializeComponent();
            InitializeWindowBehavior();
            ErrorMessage = LanguageManager.Instance["PCT_DefaultErrorText"]; // 默认错误信息国际化
        }

        /// <summary>
        /// 静态ShowCrashTipDialog方法，方便直接调用显示崩溃提示窗口并返回用户操作结果。
        /// D1: 内部强制 Dispatcher 编组；Application.Current 为 null 时降级为“写日志+退出”，绝不构造窗口。
        /// D2: 崩溃信息先落盘再弹窗。
        /// </summary>
        /// <param name="errorMessage">可选的错误信息</param>
        /// <param name="exception">可选的异常对象</param>
        /// <returns>用户点击的按钮结果</returns>
        public static CrashTipResult ShowCrashTipDialog(string? errorMessage = null, Exception? exception = null)
        {
            // D1: Application.Current 为 null（启动极早期或终结器线程）时绝不构造 WPF 窗口
            if (Application.Current is null)
            {
                AppLogger.Error("[CrashNoUI] " + (exception?.ToString() ?? errorMessage ?? "Unknown crash"), exception, category: LogCategory.System);
                WriteCrashReport(errorMessage, exception);
                return CrashTipResult.Close;
            }

            // D1: 强制 Dispatcher 编组——从非 UI 线程调用时同步切到 UI 线程
            Dispatcher dispatcher = Application.Current.Dispatcher;
            if (!dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => ShowCrashTipDialogCore(errorMessage, exception));
            }

            return ShowCrashTipDialogCore(errorMessage, exception);
        }

        private static CrashTipResult ShowCrashTipDialogCore(string? errorMessage, Exception? exception)
        {
            // D2: 崩溃信息先落盘再弹窗
            WriteCrashReport(errorMessage, exception);

            try
            {
                // 构建错误信息
                string messageToShow = LanguageManager.Instance["PCT_DefaultErrorText"];

                if (!string.IsNullOrEmpty(errorMessage))
                {
                    messageToShow = errorMessage;
                }
                else if (exception != null)
                {
                    StringBuilder exceptionInfo = new StringBuilder();
                    exceptionInfo.AppendLine($"{LanguageManager.Instance["PCT_ExceptionTypeLabel"]}{exception.GetType().Name}");
                    exceptionInfo.AppendLine($"{LanguageManager.Instance["PCT_ExceptionMessageLabel"]}{exception.Message}");
                    exceptionInfo.AppendLine($"\n{LanguageManager.Instance["PCT_StackTraceLabel"]}");
                    exceptionInfo.AppendLine(exception.StackTrace);

                    if (exception.InnerException != null)
                    {
                        exceptionInfo.AppendLine($"\n{LanguageManager.Instance["PCT_InnerExceptionLabel"]}");
                        exceptionInfo.AppendLine($"{LanguageManager.Instance["PCT_ExceptionTypeLabel"]}{exception.InnerException.GetType().Name}");
                        exceptionInfo.AppendLine($"{LanguageManager.Instance["PCT_ExceptionMessageLabel"]}{exception.InnerException.Message}");
                    }

                    messageToShow = exceptionInfo.ToString();
                }

                // 创建并显示崩溃提示窗口
                ProgramCrashTip crashTip = new ProgramCrashTip(messageToShow);
                crashTip.ShowDialog();

                // 返回用户点击的按钮结果
                if (crashTip.ReturnResult != null)
                {
                    if (crashTip.ReturnResult == true)
                    {
                        return CrashTipResult.Restart;
                    }
                    else if (crashTip.ReturnResult == false)
                    {
                        return CrashTipResult.Close;
                    }
                }
            }
            catch (Exception ex)
            {
                // 如果显示崩溃提示窗口本身失败，则使用简单的MessageBox显示错误
                System.Windows.MessageBox.Show($"{LanguageManager.Instance["PCT_ShowCrashTipFailedText"]}{exception?.Message}", LanguageManager.Instance["PCT_ShowCrashTipFailedTitle"], MessageBoxButton.OK, MessageBoxImage.Error);
                AppLogger.Error(exception?.Message ?? ex.Message, category: LogCategory.System);
            }
            return CrashTipResult.None;
        }

        /// <summary>
        /// D2: 将崩溃现场写入 {LogDir}/Crash/crash-{timestamp}.json，包含异常类型/堆栈/线程名/最近 100 条环形日志。
        /// 写入失败不抛出（崩溃路径上任何二次异常都应吞掉以保证主流程继续）。
        /// </summary>
        private static void WriteCrashReport(string? errorMessage, Exception? exception)
        {
            try
            {
                string crashDir = Path.Combine(AppPathPlaceholder.DefaultLogsDirectory, "Crash");
                Directory.CreateDirectory(crashDir);
                string fileName = $"crash-{DateTime.Now:yyyyMMddHHmmss}-{Process.GetCurrentProcess().Id}.json";
                string filePath = Path.Combine(crashDir, fileName);

                var report = new Dictionary<string, object?>
                {
                    ["timestamp"] = DateTime.Now.ToString("O"),
                    ["thread"] = System.Threading.Thread.CurrentThread.Name ?? $"Thread#{System.Threading.Thread.CurrentThread.ManagedThreadId}",
                    ["process"] = Process.GetCurrentProcess().ProcessName,
                    ["pid"] = Process.GetCurrentProcess().Id,
                    ["errorMessage"] = errorMessage,
                    ["exceptionType"] = exception?.GetType().FullName,
                    ["exceptionMessage"] = exception?.Message,
                    ["stackTrace"] = exception?.StackTrace,
                    ["innerException"] = exception?.InnerException?.ToString(),
                };

                // 最近 100 条环形日志
                if (AppLogger.Current is { } logger)
                {
                    var entries = logger.GetLogEntries();
                    int skip = Math.Max(0, entries.Count - 100);
                    report["recentLogs"] = entries.Skip(skip).Select(e => new
                    {
                        time = e.Time.ToString("O"),
                        level = e.Level.ToString(),
                        message = e.Message
                    }).ToArray();
                }

                string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(filePath, json, new UTF8Encoding(false));
            }
            catch
            {
                // 崩溃报告写入失败不能影响主流程
            }
        }

        /// <summary>
        /// 带错误信息的构造函数
        /// </summary>
        /// <param name="errorMessage">错误信息</param>
        public ProgramCrashTip(string errorMessage)
        {
            InitializeComponent();
            InitializeWindowBehavior();
            ErrorMessage = errorMessage;
        }

        /// <summary>
        /// 初始化窗口行为
        /// </summary>
        private void InitializeWindowBehavior()
        {
            // 设置窗口为模态对话框，确保不会将Owner设置为它本身
            if (Application.Current.MainWindow != null && Application.Current.MainWindow != this)
            {
                this.Owner = Application.Current.MainWindow;
            }

            // 添加动画效果（关闭动画时不淡入，直接以不透明呈现）
            this.Loaded += (sender, e) =>
            {
                if (!MotionManager.ShouldAnimate)
                {
                    return;
                }

                // 添加淡入效果
                this.Opacity = 0;
                var fadeInAnimation = new System.Windows.Media.Animation.DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = TimeSpan.FromSeconds(0.3)
                };
                this.BeginAnimation(System.Windows.Window.OpacityProperty, fadeInAnimation);
            };
        }

        /// <summary>
        /// 复制错误信息按钮点击事件
        /// </summary>
        private void CopyErrorButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 将错误信息复制到剪贴板
                Clipboard.SetText(ErrorMessage);

                // 显示提示信息
                Growl.Success(LanguageManager.Instance["PCT_CopySuccessText"], "ProgramCrashMsg");
            }
            catch (Exception ex)
            {
                // 复制失败时显示错误信息
                Growl.Warning(LanguageManager.Instance["PCT_CopyFailedText"] + ex.Message, "ProgramCrashMsg");
                AppLogger.Error(LanguageManager.Instance["PCT_CopyFailedText"] + ex.Message, ex, category: LogCategory.System);
            }
        }

        /// <summary>
        /// 淡出到 0 后执行收尾（三个按钮同一口径）；关掉「动画效果」时不播淡出，直接收尾，
        /// 少的是 0.2s 等待而不是行为差异（弹窗该关仍旧关）
        /// </summary>
        private void FadeOutThen(Action afterFade)
        {
            if (!MotionManager.ShouldAnimate)
            {
                afterFade();
                return;
            }

            var fadeOutAnimation = new System.Windows.Media.Animation.DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = TimeSpan.FromSeconds(0.2)
            };
            fadeOutAnimation.Completed += (s, args) => afterFade();
            this.BeginAnimation(System.Windows.Window.OpacityProperty, fadeOutAnimation);
        }

        /// <summary>
        /// 重新启动按钮点击事件
        /// </summary>
        private void RestartButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                FadeOutThen(() =>
                {
                    // 设置DialogResult为true表示点击了重启按钮
                    ReturnResult = true;
                    this.DialogResult = true;
                    this.Close();
                });
            }
            catch (Exception ex)
            {
                Growl.Warning(LanguageManager.Instance["PCT_ActionFailedText"] + ex.Message, "ProgramCrashMsg");
                AppLogger.Error(LanguageManager.Instance["PCT_RestartFailedLogText"] + ex.Message, category: LogCategory.System);
            }
        }

        /// <summary>
        /// 关闭程序按钮点击事件
        /// </summary>
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            FadeOutThen(() =>
            {
                // 设置DialogResult为false表示点击了关闭按钮
                ReturnResult = false;
                this.DialogResult = false;
                this.Close();
            });
        }

        private void ContinueButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                FadeOutThen(() =>
                {
                    // 设置DialogResult为null表示点击了继续按钮
                    ReturnResult = null;
                    this.DialogResult = null;
                    this.Close();
                });
            }
            catch (Exception ex)
            {
                Growl.Warning(LanguageManager.Instance["PCT_ActionFailedText"] + ex.Message, "ProgramCrashMsg");
                AppLogger.Error(LanguageManager.Instance["PCT_ContinueFailedLogText"] + ex.Message, category: LogCategory.System);
            }
        }
    }
}
