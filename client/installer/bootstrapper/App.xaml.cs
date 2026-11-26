using System.Windows;
using System.Windows.Threading;
using AppFramework.Installer.Engine;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;
using AppFramework.Installer.ViewModels;

namespace AppFramework.Installer;

/// <summary>
/// 引导器入口：解析命令行 → 分派模式。
/// - VerySilent / 静默卸载：无 UI 后台执行完即退出（ST-12 在线更新走此路）。
/// - Interactive / Silent / Repair / Uninstall：弹向导（WizardViewModel 内部按模式短路页面）。
/// </summary>
public partial class App : System.Windows.Application
{
    private InstallerLogger _logger = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        _logger = new InstallerLogger();
        CommandLineOptions options = CommandLineOptions.Parse(e.Args);

        // 合一体无动词时的启发式：若本 exe 正从已装 {app}\Uninstall\ 目录运行（父目录为 AppFramework 安装根
        // 且含主程序），则用户双击的其实是卸载器 → 默认进卸载模式（对齐 Inno 独立 unins000.exe 习惯）。
        if (options.Mode == RunMode.Interactive && IsLaunchedFromInstalledUninstallDir())
        {
            options = CommandLineOptions.Parse(System.Linq.Enumerable.ToArray(
                System.Linq.Enumerable.Append(e.Args, "/UNINSTALL")));
            _logger.Info("未带动词但从 {app}\\Uninstall 启动 → 推定为卸载。");
        }

        _logger.Info($"启动模式={options.Mode}；参数：{string.Join(' ', e.Args)}");

        InstallManifest manifest;
        try
        {
            manifest = InstallManifest.Load();
        }
        catch (Exception ex)
        {
            _logger.Error("清单加载失败", ex);
            MessageBox.Show("安装程序配置损坏，无法继续：" + ex.Message, "AppFramework 安装",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var runner = new SetupRunner(manifest, _logger, options);

        bool headless = options.Mode == RunMode.VerySilent
            || (options.Mode == RunMode.Uninstall && options.SuppressMsgBoxes)
            || (options.Mode == RunMode.Repair && options.SuppressMsgBoxes);

        if (headless)
        {
            RunHeadless(runner, options);
        }
        else
        {
            var vm = new WizardViewModel(runner);
            vm.LoggerAttach(_logger);
            var window = new MainWindow { DataContext = vm };
            MainWindow = window;
            window.Closed += (_, _) => Shutdown();
            window.Show();
        }
    }

    /// <summary>无 UI 后台执行安装或卸载，完成后退出并回传退出码。</summary>
    private void RunHeadless(SetupRunner runner, CommandLineOptions options)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            InstallContext? ctx = null;
            int exitCode = 0;
            try
            {
                ctx = runner.BuildContext();
                // 按本次操作产品身份等待：本产品应用退出即可；旧版无后缀互斥体一并探测（升级兼容）。
                AppInstanceWaiter.WaitForExit(TimeSpan.FromSeconds(20),
                    () => _logger.Warn("应用可能仍在运行，占用文件将记入失败清单。"), ctx.ProductKey);

                if (options.Mode == RunMode.Uninstall)
                    runner.RunUninstallAsync(ctx, null, CancellationToken.None).GetAwaiter().GetResult();
                else
                    runner.RunInstallAsync(ctx, null, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.Error("静默安装/卸载失败", ex);
                exitCode = 1;
            }
            finally
            {
                if (ctx is not null) SetupRunner.CleanupWork(ctx);
                Dispatcher.Invoke(() => Shutdown(exitCode));
            }
        });
    }

    /// <summary>当前进程是否从已装的 {app}\Uninstall\ 目录启动（父目录名=Uninstall 且其父目录含 AppFramework.exe）。</summary>
    private static bool IsLaunchedFromInstalledUninstallDir()
    {
        try
        {
            string proc = Environment.ProcessPath ?? string.Empty;
            if (proc.Length == 0) return false;
            string? dir = System.IO.Path.GetDirectoryName(proc);
            if (dir is null) return false;
            if (!string.Equals(System.IO.Path.GetFileName(dir), InstallerConstants.UninstallDirName, System.StringComparison.OrdinalIgnoreCase))
                return false;
            string? appRoot = System.IO.Path.GetDirectoryName(dir);
            return appRoot is not null &&
                   System.IO.File.Exists(System.IO.Path.Combine(appRoot, InstallerConstants.AppExeName));
        }
        catch { return false; }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.Error("未处理异常", e.Exception);
        MessageBox.Show("安装程序发生未处理异常：" + e.Exception.Message, "AppFramework 安装",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Shutdown(1);
    }
}
