using System.Windows;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.View.Setting;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 文档阅读窗启动器：文档页条目上「查看」按钮的唯一开窗入口（口径同 <see cref="Logging.HistoryLogLauncher"/>）。
    /// <para>
    /// 非模态 + 单实例复用：读文档常与“回列表挑下一篇”同时进行，模态会挡住主窗；
    /// 已打开时只激活并置前，再点别的文档只是换掉窗内内容（页面 VM 写同一个 <see cref="DocumentReaderViewModel"/>）。
    /// </para>
    /// <para>
    /// 刻意不设 Owner：被拥有的窗口恒在 Owner 之上，会让本窗看起来“强制置顶”、主窗永远盖不住它；
    /// 改为独立顶层窗口后，叠加次序只由窗口自身的 <see cref="System.Windows.Window.Topmost"/>
    /// （AntWindow 标题栏置顶按钮）决定。
    /// </para>
    /// </summary>
    public static class DocumentReaderLauncher
    {
        private static DocumentReaderWindow? _window;

        /// <summary>
        /// 当前挂着的阅读窗视图模型：已开窗时只取回、不开新窗也不起闪（供页面 VM 在取数前先写“正在获取…”占位）；
        /// 未开窗返回 null —— 调用方据此决定是“只更新已开窗口”还是“不为了一个提示闪一个空窗”。
        /// </summary>
        public static DocumentReaderViewModel? CurrentViewModel => _window is { IsLoaded: true } window ? window.ViewModel : null;

        /// <summary>
        /// 打开（或激活）阅读窗并返回其视图模型，供调用方写入标题/副提示/正文。
        /// 未注册或开窗失败返回 null —— 调用方据此放弃渲染，不把异常抛回列表命令管线。
        /// </summary>
        public static DocumentReaderViewModel? ShowOrActivate()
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
                    return existing.ViewModel;
                }

                DocumentReaderWindow? window = App.RootServiceProvider?.GetRequiredService<DocumentReaderWindow>();
                if (window is null)
                {
                    AppLogger.Warn("文档阅读窗未注册到容器", nameof(DocumentReaderLauncher), category: LogCategory.System);
                    return null;
                }

                window.ViewModel = App.RootServiceProvider?.GetRequiredService<DocumentReaderViewModel>();

                // 新窗一律从空白正文开始。窗是按次新开的（AddTransient）而 VM 是进程级单例：上一扇窗关掉后
                // 它那份 FlowDocument 还留在 VM 上，并且仍被那扇窗的 FlowDocumentScrollViewer 攥着
                // （一份 FlowDocument 同时只能属于一个阅读器）。不清掉的话，本窗激活时正文绑定会把它推给
                // 新的阅读器，直接抛「文档已属于另一个 FlowDocumentScrollViewer」。
                // 这里只摘 VM 的引用，正文由调用方（DocumentsViewModel.ShowFileAsync）马上重新渲染写入。
                if (window.ViewModel is { } viewModel)
                {
                    viewModel.Document = null;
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
                return window.ViewModel;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"打开文档阅读窗失败：{ex.Message}", ex, nameof(DocumentReaderLauncher), category: LogCategory.UserAction);
                return null;
            }
        }

        /// <summary>
        /// 主窗真正退出时连带关闭本窗：独立顶层窗口在 <c>ShutdownMode=OnLastWindowClose</c> 下
        /// 会成为“最后窗口”而阻止进程退出（托盘已隐藏主窗）。未打开时为空操作。
        /// </summary>
        public static void CloseIfOpen()
        {
            try
            {
                _window?.Close();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"关闭文档阅读窗失败：{ex.Message}", nameof(DocumentReaderLauncher), category: LogCategory.System);
            }
            finally
            {
                _window = null;
            }
        }
    }
}
