using System.Windows;
using AppFramework.Core.LogHelper.Model;
using AppFramework.ViewModels.Archive;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
namespace AppFramework.View.Archive
{
    /// <summary>
    /// 色板编辑窗口：增删改统一命名色板，确定后写回 <see cref="AppFramework.Services.ColorPaletteManager"/>。
    /// 由 <see cref="ColorPaletteEditorLauncher"/> 模态打开。基类取 hc:Window（避开 GlowWindow 光晕附属窗口）。
    /// </summary>
    public partial class ColorPaletteEditorWindow : AppFramework.UI.Controls.AntWindow, IViewFor<ColorPaletteEditorViewModel>
    {
        private ColorPaletteEditorViewModel? _viewModel;

        public ColorPaletteEditorViewModel? ViewModel
        {
            get => _viewModel;
            set
            {
                _viewModel = value;
                DataContext = value;
                if (value is not null)
                {
                    value.CloseAction = confirmed =>
                    {
                        DialogResult = confirmed;
                        Close();
                    };
                }
            }
        }

        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as ColorPaletteEditorViewModel; }

        public ColorPaletteEditorWindow()
        {
            InitializeComponent();

            // 底栏：确定写回并关窗，取消直接关（行内增删改/改色走 XAML 的 Command 绑定，无需 ReactiveUI 激活）
            OkButton.Click += (_, _) => ViewModel?.Confirm();
            CancelButton.Click += (_, _) =>
            {
                DialogResult = false;
                Close();
            };
        }
    }

    /// <summary>
    /// 色板编辑窗启动器：模态打开色板管理窗口（对齐 <see cref="RangeEditorLauncher"/> 的开窗取父窗口径）。
    /// </summary>
    public static class ColorPaletteEditorLauncher
    {
        /// <summary>模态打开色板编辑窗；确定返回 true，取消/失败返回 false。</summary>
        public static bool Edit()
        {
            try
            {
                ColorPaletteEditorWindow? window =
                    App.RootServiceProvider?.GetRequiredService<ColorPaletteEditorWindow>();
                if (window is null)
                {
                    return false;
                }

                window.Owner = ResolveOwner();
                window.ViewModel = new ColorPaletteEditorViewModel();
                return window.ShowDialog() == true;
            }
            catch (Exception ex)
            {
                AppFramework.Core.LogHelper.AppLogger.Error($"Failed to open color palette editor: {ex.Message}", ex, category: LogCategory.UserAction);
                return false;
            }
        }

        private static Window? ResolveOwner()
        {
            if (System.Windows.Input.Keyboard.FocusedElement is DependencyObject source
                && Window.GetWindow(source) is { } focused)
            {
                return focused;
            }

            return System.Windows.Application.Current?.MainWindow;
        }
    }
}
