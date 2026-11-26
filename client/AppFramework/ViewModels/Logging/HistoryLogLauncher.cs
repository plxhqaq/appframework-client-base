using System.Windows;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.View.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.ViewModels.Logging
{
    /// <summary>
    /// 历史日志窗口启动器：主窗体日志面板「历史日志」按钮的唯一入口。
    /// <para>
    /// 非模态 + 单实例复用：日志排查常在"跑测试 / 看页面"的同时进行，模态会挡住主窗；
    /// 已打开时只激活并置前，避免叠出多份查询状态与重复的文件扫描。
    /// </para>
    /// <para>
    /// 刻意不设 Owner（同 <c>DeviceFunctionWindow</c>）：被拥有的窗口恒在 Owner 之上，
    /// 会让本窗看起来“强制置顶”、主窗永远盖不住它；改为独立顶层窗口后，叠加次序只由
    /// 窗口自身的 <see cref="System.Windows.Window.Topmost"/>（AntWindow 标题栏置顶按钮）决定。
    /// </para>
    /// </summary>
    public static class HistoryLogLauncher
    {
        private static HistoryLogWindow? _window;

        /// <summary>
        /// 打开（或激活）历史日志窗口。失败只记日志，不影响主流程。
        /// </summary>
        public static void Show()
        {
            try
            {
                if (_window is { IsLoaded: true } existing)
                {
                    if (existing.WindowState == WindowState.Minimized)
                    {
                        existing.WindowState = WindowState.Normal;
                    }

                    existing.Activate();
                    return;
                }

                HistoryLogWindow? window = App.RootServiceProvider?.GetRequiredService<HistoryLogWindow>();
                if (window is null)
                {
                    AppLogger.Warn("历史日志窗口未注册到容器", nameof(HistoryLogLauncher), category: LogCategory.System);
                    return;
                }

                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_window, window))
                    {
                        _window = null;
                    }
                };

                _window = window;
                window.Show();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"打开历史日志窗口失败：{ex.Message}", ex, nameof(HistoryLogLauncher), category: LogCategory.UserAction);
            }
        }

        /// <summary>
        /// 主窗真正退出时连带关闭本窗：独立顶层窗口在 <c>ShutdownMode=OnLastWindowClose</c> 下
        /// 会成为“最后窗口”而阻止进程退出。未打开时为空操作。
        /// </summary>
        public static void CloseIfOpen()
        {
            try
            {
                _window?.Close();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"关闭历史日志窗口失败：{ex.Message}", nameof(HistoryLogLauncher), category: LogCategory.System);
            }
            finally
            {
                _window = null;
            }
        }
    }
}
