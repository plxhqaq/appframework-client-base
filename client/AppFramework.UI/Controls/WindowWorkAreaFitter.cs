using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 弹窗工作区适配器：按目标显示器工作区夹取窗口最小/初始尺寸与位置，
    /// 保证窗口顶部标题/操作栏始终留在屏幕内且可拖动关闭；适应不同分辨率触屏。
    /// AntWindow 构造自动挂载，非 AntWindow 的普通弹窗在构造时显式 Attach。
    /// </summary>
    public static class WindowWorkAreaFitter
    {
        private const double EdgeMargin = 8.0;
        private const int MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const int MONITOR_DEFAULTTOPRIMARY = 0x00000001;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private static readonly ConditionalWeakTable<Window, State> States = new();

        /// <summary>挂载工作区适配（同一窗口重复调用无副作用）。</summary>
        public static void Attach(Window window)
        {
            if (window is null)
            {
                return;
            }

            States.GetValue(window, static w => new State(w));
        }

        private sealed class State
        {
            private readonly Window _window;
            private bool _sourceApplied;
            private bool _loadedApplied;
            private bool _renderApplied;

            private bool _temporaryMaxWidthApplied;
            private bool _temporaryMaxHeightApplied;
            private double _originalMaxWidth = double.PositiveInfinity;
            private double _originalMaxHeight = double.PositiveInfinity;

            public State(Window window)
            {
                _window = window;
                window.SourceInitialized += OnSourceInitialized;
                window.Loaded += OnLoaded;
                window.ContentRendered += OnContentRendered;
            }

            private void OnSourceInitialized(object? sender, EventArgs e)
            {
                if (_sourceApplied)
                {
                    return;
                }

                _sourceApplied = true;
                if (!TryGetWorkAreaDip(_window, out double workWidth, out double workHeight))
                {
                    return;
                }

                double availableWidth = Math.Max(1, workWidth - (EdgeMargin * 2));
                double availableHeight = Math.Max(1, workHeight - (EdgeMargin * 2));
                ClampMinimums(availableWidth, availableHeight);
                ApplySize(availableWidth, availableHeight, allowCommitManual: false, finalPass: false);
            }

            private void OnLoaded(object? sender, RoutedEventArgs e)
            {
                if (!_loadedApplied)
                {
                    _loadedApplied = true;
                    ApplyFit(allowCommitManual: false, finalPass: false);
                }
                else
                {
                    ClampPositionInWorkArea();
                }
            }

            private void OnContentRendered(object? sender, EventArgs e)
            {
                if (_renderApplied)
                {
                    return;
                }

                _renderApplied = true;
                ApplyFit(allowCommitManual: true, finalPass: true);
            }

            private void ApplyFit(bool allowCommitManual, bool finalPass)
            {
                if (_window.WindowState != WindowState.Normal)
                {
                    return;
                }

                if (!TryGetWorkAreaDip(_window, out double workWidth, out double workHeight))
                {
                    ClampPositionInWorkArea();
                    return;
                }

                double availableWidth = Math.Max(1, workWidth - (EdgeMargin * 2));
                double availableHeight = Math.Max(1, workHeight - (EdgeMargin * 2));
                ClampMinimums(availableWidth, availableHeight);
                ApplySize(availableWidth, availableHeight, allowCommitManual, finalPass);
                ClampPositionInWorkArea();
            }

            private void ClampMinimums(double availableWidth, double availableHeight)
            {
                if (_window.MinWidth > availableWidth)
                {
                    _window.MinWidth = availableWidth;
                }

                if (_window.MinHeight > availableHeight)
                {
                    _window.MinHeight = availableHeight;
                }
            }

            private void ApplySize(double availableWidth, double availableHeight, bool allowCommitManual, bool finalPass)
            {
                SizeToContent mode = _window.SizeToContent;
                bool widthAuto = mode is SizeToContent.Width or SizeToContent.WidthAndHeight;
                bool heightAuto = mode is SizeToContent.Height or SizeToContent.WidthAndHeight;

                if (widthAuto)
                {
                    CapTemporaryMaxWidth(availableWidth);
                }
                else
                {
                    double desiredWidth = double.IsNaN(_window.Width) ? _window.ActualWidth : _window.Width;
                    if (desiredWidth > availableWidth + 0.5)
                    {
                        _window.Width = Math.Max(_window.MinWidth, availableWidth);
                    }
                }

                if (heightAuto)
                {
                    CapTemporaryMaxHeight(availableHeight);
                }
                else
                {
                    double desiredHeight = double.IsNaN(_window.Height) ? _window.ActualHeight : _window.Height;
                    if (desiredHeight > availableHeight + 0.5)
                    {
                        _window.Height = Math.Max(_window.MinHeight, availableHeight);
                    }
                }

                // SizeToContent 情形：内容自动尺寸在首帧后仍可能大于工作区，转 Manual 并夹取实际尺寸
                if (mode != SizeToContent.Manual
                    && allowCommitManual
                    && (_window.ActualWidth > availableWidth + 0.5 || _window.ActualHeight > availableHeight + 0.5))
                {
                    double targetWidth = Math.Clamp(_window.ActualWidth, _window.MinWidth, availableWidth);
                    double targetHeight = Math.Clamp(_window.ActualHeight, _window.MinHeight, availableHeight);
                    _window.SizeToContent = SizeToContent.Manual;
                    RestoreTemporaryMax();
                    _window.Width = targetWidth;
                    _window.Height = targetHeight;
                    return;
                }

                // 可拉伸窗首帧后恢复原有 Max 限制（避免临时上限影响后续最大化铺满工作区）
                if (finalPass
                    && _window.SizeToContent != SizeToContent.Manual
                    && _window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip)
                {
                    RestoreTemporaryMax();
                }
            }

            private void CapTemporaryMaxWidth(double availableWidth)
            {
                if (_window.MaxWidth > availableWidth)
                {
                    if (!_temporaryMaxWidthApplied)
                    {
                        _originalMaxWidth = _window.MaxWidth;
                        _temporaryMaxWidthApplied = true;
                    }

                    _window.MaxWidth = availableWidth;
                }
            }

            private void CapTemporaryMaxHeight(double availableHeight)
            {
                if (_window.MaxHeight > availableHeight)
                {
                    if (!_temporaryMaxHeightApplied)
                    {
                        _originalMaxHeight = _window.MaxHeight;
                        _temporaryMaxHeightApplied = true;
                    }

                    _window.MaxHeight = availableHeight;
                }
            }

            private void RestoreTemporaryMax()
            {
                if (_temporaryMaxWidthApplied)
                {
                    _temporaryMaxWidthApplied = false;
                    _window.MaxWidth = _originalMaxWidth;
                }

                if (_temporaryMaxHeightApplied)
                {
                    _temporaryMaxHeightApplied = false;
                    _window.MaxHeight = _originalMaxHeight;
                }
            }

            private void ClampPositionInWorkArea()
            {
                if (_window.WindowState != WindowState.Normal)
                {
                    return;
                }

                IntPtr hwnd = new WindowInteropHelper(_window).Handle;
                if (hwnd == IntPtr.Zero)
                {
                    return;
                }

                IntPtr monitor = GetTargetMonitor(_window);
                if (monitor == IntPtr.Zero)
                {
                    return;
                }

                MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(monitor, ref monitorInfo) || !GetWindowRect(hwnd, out RECT rect))
                {
                    return;
                }

                RECT work = monitorInfo.rcWork;
                int workWidth = work.Right - work.Left;
                int workHeight = work.Bottom - work.Top;
                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;
                if (width <= 0 || height <= 0 || workWidth <= 0 || workHeight <= 0)
                {
                    return;
                }

                uint dpi = GetDpiForWindow(hwnd);
                if (dpi == 0)
                {
                    dpi = 96;
                }

                int margin = (int)Math.Round(EdgeMargin * dpi / 96.0);
                bool resized = false;

                // 兜底：若窗口实际物理尺寸仍大于工作区，先夹到工作区大小，保证关闭按钮在屏内
                if (width > workWidth)
                {
                    width = workWidth;
                    resized = true;
                }

                if (height > workHeight)
                {
                    height = workHeight;
                    resized = true;
                }

                int minX = work.Left + margin;
                int maxX = work.Right - margin - width;
                int x = maxX < minX ? work.Left : Math.Clamp(rect.Left, minX, maxX);

                int minY = work.Top + margin;
                int maxY = work.Bottom - margin - height;
                int y = maxY < minY ? work.Top : Math.Clamp(rect.Top, minY, maxY);

                if (resized)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                else if (x != rect.Left || y != rect.Top)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }

            private static bool TryGetWorkAreaDip(Window window, out double width, out double height)
            {
                width = 0;
                height = 0;
                IntPtr monitor = GetTargetMonitor(window);
                if (monitor == IntPtr.Zero)
                {
                    Rect fallback = SystemParameters.WorkArea;
                    width = fallback.Width;
                    height = fallback.Height;
                    return width > 0 && height > 0;
                }

                MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(monitor, ref monitorInfo))
                {
                    Rect fallback = SystemParameters.WorkArea;
                    width = fallback.Width;
                    height = fallback.Height;
                    return width > 0 && height > 0;
                }

                uint dpi = 0;
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    dpi = GetDpiForWindow(hwnd);
                }

                if (dpi == 0 && window.Owner is Window owner)
                {
                    IntPtr ownerHwnd = new WindowInteropHelper(owner).Handle;
                    if (ownerHwnd != IntPtr.Zero)
                    {
                        dpi = GetDpiForWindow(ownerHwnd);
                    }
                }

                if (dpi == 0)
                {
                    dpi = 96;
                }

                double scale = dpi / 96.0;
                width = (monitorInfo.rcWork.Right - monitorInfo.rcWork.Left) / scale;
                height = (monitorInfo.rcWork.Bottom - monitorInfo.rcWork.Top) / scale;
                return width > 0 && height > 0;
            }

            private static IntPtr GetTargetMonitor(Window window)
            {
                if (window.Owner is Window owner)
                {
                    IntPtr ownerHwnd = new WindowInteropHelper(owner).Handle;
                    if (ownerHwnd != IntPtr.Zero)
                    {
                        return MonitorFromWindow(ownerHwnd, MONITOR_DEFAULTTONEAREST);
                    }
                }

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    return MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                }

                return MonitorFromWindow(IntPtr.Zero, MONITOR_DEFAULTTOPRIMARY);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);
    }
}
