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
    /// 范围可视化编辑器启动器：范围输入框（工具参数 / 判定范围 / 分级范围）共用的唯一开窗入口。
    /// </summary>
    /// <remarks>
    /// 为什么走静态入口而不是各宿主各写一遍：宿主有四类（参数项、输出项 X/Y 范围、分级规则行），
    /// 开窗 + 取父窗 + 判确认 + 取结果串的逻辑完全一致。
    /// 模态执行：范围编辑是"改一个字符串"的短任务，与非模态的图编辑不存在并发诉求，
    ///           模态也顺带避开"弹窗与画布同时抢脏标记"的时序问题。
    /// </remarks>
    public static class RangeEditorLauncher
    {
        /// <summary>
        /// 模态打开范围编辑器。
        /// </summary>
        /// <param name="current">范围输入框当前串（"[0,5];[1,2]" 形态，可为空）</param>
        /// <returns>用户点确定后的新串；取消或打开失败返回 null（调用方保持原值）</returns>
        public static string? Edit(string? current)
        {
            try
            {
                RangeEditorWindow? window = App.RootServiceProvider?.GetRequiredService<RangeEditorWindow>();
                if (window is null)
                {
                    return null;
                }

                window.Owner = ResolveOwner();
                return window.Edit(current) ? window.ResultText : null;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to open range editor: {ex.Message}", ex, category: LogCategory.UserAction);
                return null;
            }
        }

        /// <summary>
        /// 取当前活动窗口作为父窗：焦点元素所在窗口即被编辑输入框的宿主
        /// （属性面板、节点编辑大窗、嵌套弹窗都能正确定位），取不到再退回主窗。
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
