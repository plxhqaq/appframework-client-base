using System.Windows;
using System.Windows.Input;
using AppFramework.Core.LogHelper.Model;
using AppFramework.View.Archive;
using Microsoft.Extensions.DependencyInjection;
// 别名：避开 AppFramework.Core.LogHelper 命名空间与同名类的查找歧义
using AppLogger = AppFramework.Core.LogHelper.AppLogger;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 可复用表达式编辑器启动器：向导计算项与节点编辑器「数学表达式」参数共用的唯一开窗入口。
    /// 完全复制 <see cref="RangeEditorLauncher"/> 结构（取焦点窗口作父窗、try/catch 落日志、取消返回 null）。
    /// </summary>
    /// <remarks>
    /// 模态执行：表达式编辑是"改一段文本 + 选变量轴"的短任务；确定前 VM 已强制编译校验，
    ///           取消或打开失败一律返回 null，调用方保持原值，不产生半成品回写。
    /// </remarks>
    public static class ExpressionEditorLauncher
    {
        /// <summary>
        /// 模态打开表达式编辑器。
        /// </summary>
        /// <param name="request">开窗请求（初始文本 + 可插入变量集合 + 轴选择开关）</param>
        /// <returns>用户点确定后的表达式文本；取消或打开失败返回 null（调用方保持原值）</returns>
        public static string? Edit(ExpressionEditorRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            try
            {
                ExpressionEditorWindow? window = App.RootServiceProvider?.GetRequiredService<ExpressionEditorWindow>();
                if (window is null)
                {
                    return null;
                }

                window.Owner = ResolveOwner();
                return window.Edit(request) ? window.ResultText : null;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to open expression editor: {ex.Message}", ex, category: LogCategory.UserAction);
                return null;
            }
        }

        /// <summary>
        /// 模态打开表达式编辑器并返回完整结果（Custom 模式宿主需同时取变量集合写回）。
        /// </summary>
        /// <returns>确定时返回文本 + 已定义变量集合；取消或打开失败返回 null。</returns>
        public static ExpressionEditorResult? EditWithVariables(ExpressionEditorRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            try
            {
                ExpressionEditorWindow? window = App.RootServiceProvider?.GetRequiredService<ExpressionEditorWindow>();
                if (window is null)
                {
                    return null;
                }

                window.Owner = ResolveOwner();
                return window.Edit(request)
                    ? new ExpressionEditorResult(window.ResultText, window.ResultVariables)
                    : null;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to open expression editor: {ex.Message}", ex, category: LogCategory.UserAction);
                return null;
            }
        }

        /// <summary>
        /// 取当前活动窗口作为父窗：焦点元素所在窗口即被编辑输入框的宿主，取不到再退回主窗。
        /// </summary>
        private static Window? ResolveOwner()
        {
            if (Keyboard.FocusedElement is DependencyObject source
                && Window.GetWindow(source) is { } focused)
            {
                return focused;
            }

            return System.Windows.Application.Current?.MainWindow;
        }
    }
}
