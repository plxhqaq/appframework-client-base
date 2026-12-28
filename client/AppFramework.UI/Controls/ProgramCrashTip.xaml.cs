using System.Diagnostics;
using System.IO;
using System.Reflection;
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
            string? reportPath = WriteCrashReport(errorMessage, exception);

            try
            {
                // 构建可读诊断摘要（错误类型/消息、关键调用帧、内部异常、报告与日志位置）
                string messageToShow = BuildDiagnosticSummary(errorMessage, exception, reportPath);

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
        private static string? WriteCrashReport(string? errorMessage, Exception? exception)
        {
            try
            {
                string logDirectory = AppPathPlaceholder.DefaultLogsDirectory;
                string crashDir = Path.Combine(logDirectory, "Crash");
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
                    ["reportPath"] = filePath,
                    ["logDirectory"] = logDirectory,
                    ["summary"] = BuildDiagnosticSummary(errorMessage, exception, filePath),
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
                return filePath;
            }
            catch
            {
                // 崩溃报告写入失败不能影响主流程
                return null;
            }
        }

        /// <summary>
        /// 生成面向现场人员的可读诊断摘要：错误类型/消息、过滤后的关键调用帧、内部异常链、报告路径与日志目录。
        /// 崩溃路径上任何异常都必须吞掉并退回最简文本。
        /// </summary>
        private static string BuildDiagnosticSummary(string? errorMessage, Exception? exception, string? reportPath)
        {
            try
            {
                StringBuilder sb = new();
                sb.AppendLine(Text("PCT_DiagnosticsSummary", "PCT_DiagnosticsSummary"));

                bool hasErrorText = !string.IsNullOrWhiteSpace(errorMessage);
                if (hasErrorText)
                    sb.AppendLine($"{Text("PCT_ExceptionMessageLabel", "PCT_ExceptionMessageLabel")} {errorMessage!.Trim()}");

                if (exception is not null)
                {
                    Exception? current = exception;
                    int depth = 0;
                    while (current is not null && depth < 4)
                    {
                        string label = depth == 0
                            ? Text("PCT_ExceptionTypeLabel", "PCT_ExceptionTypeLabel")
                            : Text("PCT_InnerExceptionLabel", "PCT_InnerExceptionLabel");
                        sb.AppendLine($"{label} {current.GetType().FullName}");
                        bool messageCovered = depth == 0 && hasErrorText
                            && errorMessage!.Contains(current.Message, StringComparison.Ordinal);
                        if (!messageCovered)
                            sb.AppendLine($"{Text("PCT_ExceptionMessageLabel", "PCT_ExceptionMessageLabel")} {current.Message}");

                        List<string> frames = CollectKeyFrames(current, depth == 0 ? 8 : 4);
                        if (frames.Count > 0)
                        {
                            sb.AppendLine(Text("PCT_KeyFramesLabel", "PCT_KeyFramesLabel"));
                            foreach (string frame in frames)
                                sb.AppendLine($"  {frame}");
                        }

                        current = current.InnerException;
                        depth++;
                    }
                }
                else if (!hasErrorText)
                {
                    sb.AppendLine(Text("PCT_DefaultErrorText", "PCT_DefaultErrorText"));
                }

                sb.AppendLine($"{Text("PCT_ReportPathLabel", "PCT_ReportPathLabel")} {reportPath ?? Text("PCT_ReportUnavailable", "PCT_ReportUnavailable")}");
                sb.AppendLine($"{Text("PCT_LogDirHint", "PCT_LogDirHint")} {AppPathPlaceholder.DefaultLogsDirectory}");
                sb.Append($"{Text("PCT_RecentLogsHint", "PCT_RecentLogsHint")} {Text("PCT_RecentLogsHintDetail", "PCT_RecentLogsHintDetail")}");
                return sb.ToString().TrimEnd();
            }
            catch
            {
                try
                {
                    return errorMessage ?? exception?.ToString() ?? Text("PCT_DefaultErrorText", "PCT_DefaultErrorText");
                }
                catch
                {
                    return "Crash";
                }
            }
        }

        /// <summary>收集关键调用帧（优先业务程序集，最多 maxFrames 帧），避免把整段系统堆栈塞给现场人员。</summary>
        private static List<string> CollectKeyFrames(Exception exception, int maxFrames)
        {
            List<string> all = [];
            try
            {
                StackTrace? trace = new(exception, fNeedFileInfo: true);
                StackFrame[]? frames = trace.GetFrames();
                if (frames is null) return all;
                foreach (StackFrame frame in frames)
                {
                    MethodBase? method = frame.GetMethod();
                    if (method?.DeclaringType is null) continue;
                    string typeName = method.DeclaringType.FullName ?? method.DeclaringType.Name;
                    string text = $"{typeName}.{method.Name}";
                    string? file = frame.GetFileName();
                    int line = frame.GetFileLineNumber();
                    if (!string.IsNullOrEmpty(file) && line > 0)
                        text += $" ({Path.GetFileName(file)}:{line})";
                    all.Add(text);
                }

                List<string> appFrames = [.. all.Where(IsAppFrame)];
                List<string> chosen = appFrames.Count > 0 ? appFrames : all;
                return chosen.Count > maxFrames ? [.. chosen.Take(maxFrames)] : chosen;
            }
            catch
            {
                return all;
            }
        }

        private static bool IsAppFrame(string frame) =>
            frame.StartsWith("AppFramework", StringComparison.Ordinal)
            || frame.Contains(".AppFramework.", StringComparison.Ordinal)
            || frame.StartsWith("HandyControl", StringComparison.Ordinal);

        private static string Text(string key, string fallback)
        {
            try
            {
                return LanguageManager.Instance.TryGet(key) ?? fallback;
            }
            catch
            {
                return fallback;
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

            WindowWorkAreaFitter.Attach(this);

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
