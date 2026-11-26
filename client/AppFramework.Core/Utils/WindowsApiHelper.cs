using System.Diagnostics;
using System.Runtime.InteropServices;
using AppFramework.Core.Internationalization;

namespace AppFramework.Core.Utils
{
    public static partial class WindowsApiHelper
    {
        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetForegroundWindow(IntPtr hWnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsIconic(IntPtr hWnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsWindowVisible(IntPtr hWnd);

        private const int SW_SHOW = 5;
        private const int SW_RESTORE = 9;

        /// <summary>
        /// 兜底激活现有实例。
        /// <para>
        /// 正常路径是 App 的命名激活事件（第二实例 Set、首实例自己把窗口前置），本方法只覆盖
        /// “首实例是不带该机制的旧版本”这一种情况，故只做最小干预：
        /// </para>
        /// <para>
        /// · 只在<b>最小化</b>时才 <see cref="SW_RESTORE"/>——无条件 SW_RESTORE 会把<b>最大化</b>窗口还原成普通尺寸，
        ///   这正是旧版本“重复打开应用把已打开窗口缩小”的成因；
        /// · 不可见（主窗被托盘隐藏，此时 MainWindowHandle 常常为 0）时才 <see cref="SW_SHOW"/>；
        /// · 其余情况绝不调用 ShowWindow，尺寸与最大化状态原样保留。
        /// </para>
        /// </summary>
        /// <returns>
        /// (true, 说明) = 已把窗口带到前台；(false, 失败原因) = 未激活，原因仅供写日志，不得弹窗。
        /// </returns>
        public static (bool, string) ActivateExistingInstance()
        {
            // 获取当前进程的名称，查找同名的另一个进程
            var currentProcessName = Process.GetCurrentProcess().ProcessName;
            var processes = Process.GetProcessesByName(currentProcessName);
            foreach (var process in processes)
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                    {
                        continue;
                    }

                    var mainWindowHandle = process.MainWindowHandle;
                    if (mainWindowHandle == IntPtr.Zero)
                    {
                        // 主窗还没建出来，或已被托盘隐藏（隐藏态下 MainWindowHandle 会变成 0），无法代为前置
                        return (false, LanguageManager.Instance["LOG_MainWindowHandleUnavailable"]);
                    }

                    if (IsIconic(mainWindowHandle))
                    {
                        ShowWindow(mainWindowHandle, SW_RESTORE);
                    }
                    else if (!IsWindowVisible(mainWindowHandle))
                    {
                        ShowWindow(mainWindowHandle, SW_SHOW);
                    }

                    // 前台锁：调用方不是当前前台进程时可能失败，属正常情况，如实回报给日志
                    if (!SetForegroundWindow(mainWindowHandle))
                    {
                        return (false, LanguageManager.Instance["LOG_SetForegroundFailed"]);
                    }

                    return (true, LanguageManager.Instance["LOG_ActivateInstanceSuccess"]);
                }
                finally
                {
                    process.Dispose();
                }
            }

            return (false, LanguageManager.Instance["LOG_ActivateInstanceNotFound"]);
        }
    }
}
