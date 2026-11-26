using System.Runtime.InteropServices;

namespace AppFramework.Rendering.Panels
{
    /// <summary>
    /// 老结构面板渲染的 DPI 口径：把**当前渲染线程**的 DPI 感知降为 <c>UNAWARE</c>，
    /// 等价于老程序（.NET Framework WinForms，清单没有 dpiAware —— 系统按位图整体拉伸，
    /// 程序内部的布局与字体度量始终按 96dpi 设计值计算）。
    /// <para>
    /// 为什么必须这么改：本程序是 WPF + PerMonitorV2 感知，离屏渲染线程若沿用进程上下文，
    /// WinForms 的 <c>Control.DeviceDpi</c> 与 SunnyUI 的 <c>Graphics.DpiX</c> 会拿到 144/192，
    /// SunnyUI 据此把字号、行高与内边距按 1.5/2 倍放大，而模板里的控件矩形是 96dpi 设计像素，
    /// 结果就是「文字放大后溢出控件、控件之间相互遮挡」。
    /// </para>
    /// <para>
    /// 该 API 是线程级的，不影响 WPF 主线程；老系统（Win7/Win8）没有入口点时静默降级为原行为。
    /// </para>
    /// </summary>
    internal static class LegacyDpiContext
    {
        /// <summary><c>DPI_AWARENESS_CONTEXT_UNAWARE</c>（等价老 WinForms 程序的 96dpi 口径）</summary>
        private static readonly IntPtr Unaware = new(-1);

        /// <summary>把当前线程切到 UNAWARE；返回 <c>null</c> 表示系统不支持（保持原上下文）</summary>
        /// <returns>作用域结束时恢复原上下文的句柄</returns>
        internal static IDisposable? EnterUnaware()
        {
            IntPtr previous;
            try
            {
                previous = SetThreadDpiAwarenessContext(Unaware);
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                return null;
            }

            return previous == IntPtr.Zero ? null : new RestoreScope(previous);
        }

        /// <summary>当前线程是否已处于 UNAWARE（= 按 96dpi 布局）上下文</summary>
        internal static bool IsThreadUnaware
        {
            get
            {
                try
                {
                    return AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), Unaware);
                }
                catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
                {
                    // 没有线程级 API 的系统，进程本身就是 unaware 口径
                    return true;
                }
            }
        }

        /// <summary>把线程 DPI 上下文还原（自建线程退出前还原，避免污染线程池线程）</summary>
        private sealed class RestoreScope(IntPtr previous) : IDisposable
        {
            private IntPtr _previous = previous;

            public void Dispose()
            {
                if (_previous == IntPtr.Zero)
                {
                    return;
                }

                try
                {
                    SetThreadDpiAwarenessContext(_previous);
                }
                catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
                {
                    // 同上：无 API 时无需还原
                }

                _previous = IntPtr.Zero;
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDpiAwarenessContext();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AreDpiAwarenessContextsEqual(IntPtr dpiContextA, IntPtr dpiContextB);
    }
}
