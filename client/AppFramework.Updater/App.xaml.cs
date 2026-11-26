using System.Windows;
using AppFramework.Updater.Engine;

namespace AppFramework.Updater;

/// <summary>
/// 更新器应用入口：解析命令行 → 显示无边框进度提示窗 → 后台线程跑换文件编排并把进度回灌 UI →
/// 成功则定格文案后自关，失败则保留窗口等操作者手动关闭（退出码由“关闭”按钮带出）。
/// 取代原 <c>Program.cs</c> 顶层语句（转 WPF 后入口由 App.xaml 生成的 <c>Main</c> 承担，二者不可并存）。
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 生命周期由本类显式控制（引擎完成后窗口定格文案再 Shutdown），窗口关闭即安全退出。
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // args[0] 为 exe 自身路径；命令行契约从 [1] 起（复刻原 Program 的解析口径）。
        string[] argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (!UpdaterOptionsParser.TryParse(argv, out UpdaterOptions? options, out string? parseError))
        {
            // 参数非法属异常调用（正常由本体拉起不会触发）：无目标目录可写日志，仅以系统提示框兜底后按非法退出。
            MessageBox.Show(parseError ?? "参数错误", "增量更新", MessageBoxButton.OK, MessageBoxImage.Warning);
            Environment.Exit(UpdaterConstants.ExitInvalid);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        // Progress<T> 在 UI 线程构造 → 捕获其 SynchronizationContext，引擎线程 Report 自动编组回 UI 线程渲染。
        var progress = new Progress<UpdaterProgress>(window.ApplyProgress);

        // 换文件为阻塞式文件系统事务，放到线程池执行，保持提示窗动画/文案可刷新。
        ThreadPool.QueueUserWorkItem(_ =>
        {
            UpdaterRunResult result = UpdaterEngine.Run(options!, progress);
            window.Dispatcher.Invoke(() => window.Finish(result));
        });
    }
}
