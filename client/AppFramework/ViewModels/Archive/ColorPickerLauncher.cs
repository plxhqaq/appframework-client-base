using System.Windows;
using System.Windows.Input;
using AppFramework.Core.Config.Model;
using AppFramework.Core.LogHelper.Model;
using Microsoft.Extensions.DependencyInjection;
// 别名：避开 AppFramework.Core.LogHelper 命名空间与同名类的查找歧义
using AppLogger = AppFramework.Core.LogHelper.AppLogger;

namespace AppFramework.ViewModels.Archive;

/// <summary>
/// 颜色选择器返回结果：选中的规范色值。
/// 旧版本携带“是否保存到色板”与“名称”，现相关能力已回归到色板管理窗（避免与预设色板不同步）；
/// 本契约不再包含两个字段，调用方拿到 Hex 后直接写回业务字段即可。
/// </summary>
public sealed class ColorPickResult
{
    /// <summary>选中的颜色（规范化 "#RRGGBB"）。</summary>
    public required string Hex { get; init; }
}

/// <summary>
/// 颜色选择器启动器：数据链各处「自定义...」下拉项共用的唯一开窗入口（对齐 <see cref="RangeEditorLauncher"/>）。
/// 模态打开 <see cref="AppFramework.View.Archive.ColorPickerWindow"/>，确定后返回所选色值；取消返回 null。
/// </summary>
public static class ColorPickerLauncher
{
    /// <summary>
    /// 模态打开颜色选择器。
    /// </summary>
    /// <param name="current">当前色值（打开时预选中；可为空）。</param>
    /// <returns>用户确定后的结果；取消或打开失败返回 null（调用方保持原值）。</returns>
    public static ColorPickResult? Edit(string? current)
    {
        try
        {
            AppFramework.View.Archive.ColorPickerWindow? window =
                App.RootServiceProvider?.GetRequiredService<AppFramework.View.Archive.ColorPickerWindow>();
            if (window is null)
            {
                return null;
            }

            window.Owner = ResolveOwner();
            window.Initialize(current);
            bool confirmed = window.ShowDialog() == true;
            if (!confirmed)
            {
                return null;
            }

            string normalized = ColorEntry.Normalize(window.SelectedHex);
            if (normalized.Length == 0)
            {
                return null;
            }

            return new ColorPickResult
            {
                Hex = normalized,
            };
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to open color picker: {ex.Message}", ex, category: LogCategory.UserAction);
            return null;
        }
    }

    /// <summary>取当前活动窗口作为父窗：焦点元素所在窗口即被编辑下拉的宿主，取不到退回主窗。</summary>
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
