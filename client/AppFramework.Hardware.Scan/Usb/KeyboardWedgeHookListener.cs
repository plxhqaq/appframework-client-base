// ============================================================================
//  文件：KeyboardWedgeHookListener.cs
//  说明：Windows USB 键盘仿真扫码枪监听器（WH_KEYBOARD_LL 旁路钩子）。
//        修复旧移植版的三处致命缺陷：
//        1. 旧版把钩子装在了无线程消息泵的任务线程上（ConnectAsync 全链
//           ConfigureAwait(false)），LL 钩子回调永不触发 → 完全识别不到。
//           本版在专用消息泵线程上装钩/摘钩，与调用方线程解耦。
//        2. 旧版以 flags(paramH)>0 判定"来自扫码枪"并 return 1 吞键 —— flags>0
//           实际涵盖一切扩展键/注入键/任何键的 keyup，导致整机键盘行为错乱。
//           本版对齐老程序 ScanUtilsControl.dll：只旁路观察，回调恒
//           CallNextHookEx，一个键都不吞（条码字符照常落入焦点输入框）。
//        3. 旧版退出路径不保证摘钩。本版 Stop/Dispose 走 WM_QUIT + Join，
//           消息泵退出时兜底摘钩；进程崩溃时系统亦会随进程移除 LL 钩子。
//        来源判定沿用老程序启发式：500ms 内连续击键爆发 + Enter(flags>0) 收尾。
// ============================================================================

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using AppFramework.Hardware.Scan.Abstractions;

namespace AppFramework.Hardware.Scan.Usb
{
    /// <summary>
    /// Windows 低层键盘钩子实现（旁路监听、绝不吞键）。
    /// </summary>
    public sealed class KeyboardWedgeHookListener : IKeyboardWedgeListener
    {
        /// <summary>
        /// 默认连续击键爆发间隔（毫秒），与 <see cref="Core.Config.Model.Configuration.ScanInstanceConfig.WedgeBurstIntervalMs"/>
        /// 的默认值保持一致（现场可按扫码枪实例配置覆盖；两侧一致由单测钉住）。
        /// 老程序沿用 ts=500，但现场人工用实体键盘快速录入并敲回车时会被误判为出码
        /// （钩子把按下与松开都算事件，500ms 足以把整串手打字符连成一次爆发）。
        /// 扫码枪出码的逐字符间隔实测普遍在十几毫秒内（即便枪端把字符间隔配到 50~80ms 仍有余量），
        /// 故收敛到 100ms：牺牲手打误判、保留出码容差。
        /// </summary>
        internal const int DefaultBurstIntervalMs = 100;

        private const int WH_KEYBOARD_LL = 13;
        private const int HC_ACTION = 0;
        private const int WM_QUIT = 0x0012;
        private const int VK_CAPITAL = 0x14;

        private readonly object _sync = new();
        private readonly HookProc _hookProc; // 持有委托引用，防被 GC 回收导致钩子回调野指针
        private readonly WedgeCodeAccumulator _accumulator;

        private Thread? _pumpThread;
        private uint _pumpThreadId;
        private IntPtr _hook = IntPtr.Zero;
        private Exception? _installError;
        private ManualResetEventSlim? _installSignaled;
        private volatile bool _disposed;

        /// <inheritdoc />
        public event Action<string>? BarcodeReceived;

        /// <inheritdoc />
        public event Action<Exception>? Failure;

        /// <inheritdoc />
        public bool IsRunning => Volatile.Read(ref _hook) != IntPtr.Zero;

        /// <summary>默认构造（按 <see cref="DefaultBurstIntervalMs"/> 判定连续出码）。</summary>
        public KeyboardWedgeHookListener()
            : this(DefaultBurstIntervalMs)
        {
        }

        /// <param name="burstIntervalMs">相邻按键事件算作同一次出码的最大间隔毫秒
        /// （配置项 <see cref="Core.Config.Model.Configuration.ScanInstanceConfig.WedgeBurstIntervalMs"/>；
        /// 越小越不容易把手打误判成出码，但过小时慢速枪会漏判）</param>
        public KeyboardWedgeHookListener(int burstIntervalMs)
        {
            _hookProc = HookCallback;
            _accumulator = new WedgeCodeAccumulator(
                Math.Max(1, burstIntervalMs), ResolveKeyName, clock: null, capsLock: IsCapsLockOn);
        }

        /// <inheritdoc />
        public void Start()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(KeyboardWedgeHookListener));
                }
                if (_pumpThread is not null)
                {
                    return; // 已在监听（幂等）
                }

                _installError = null;
                _installSignaled = new ManualResetEventSlim(false);
                _pumpThread = new Thread(PumpCore)
                {
                    IsBackground = true,
                    Name = "UsbScanKeyboardHook",
                };
                _pumpThread.Start();

                // 等待钩子安装结果（装钩在消息泵线程上完成，须等其就绪后才算连接成功）
                if (!_installSignaled.Wait(TimeSpan.FromSeconds(5)))
                {
                    StopCore();
                    throw new TimeoutException("USB 扫码枪键盘钩子安装超时（消息泵线程未就绪）");
                }
                if (_installError is not null)
                {
                    Exception error = _installError;
                    _pumpThread = null;
                    _installSignaled.Dispose();
                    _installSignaled = null;
                    throw error;
                }
            }
        }

        /// <inheritdoc />
        public void Stop()
        {
            lock (_sync)
            {
                StopCore();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                StopCore();
            }
        }

        /// <summary>停止：通知消息泵退出并等待摘钩完成（调用方须持有 _sync）</summary>
        private void StopCore()
        {
            Thread? thread = _pumpThread;
            if (thread is null)
            {
                // 无泵线程但钩子仍在（安装失败半途/异常残留）：兜底直接摘钩
                UnhookIfPresent();
                return;
            }
            _pumpThread = null;

            // 泵线程可能已死（未及摘钩）：直接在本线程摘钩收尾
            if (!thread.IsAlive)
            {
                UnhookIfPresent();
                _installSignaled?.Dispose();
                _installSignaled = null;
                return;
            }

            PostThreadMessageW(_pumpThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (!thread.Join(TimeSpan.FromSeconds(3)))
            {
                // Join 超时兜底：本线程直接摘钩（钩子回调此后不再进入），再置退出
                UnhookIfPresent();
                PostThreadMessageW(_pumpThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            _installSignaled?.Dispose();
            _installSignaled = null;
        }

        private void UnhookIfPresent()
        {
            IntPtr hook = Interlocked.Exchange(ref _hook, IntPtr.Zero);
            if (hook != IntPtr.Zero)
            {
                try
                {
                    UnhookWindowsHookEx(hook);
                }
                catch (Exception)
                {
                    // 摘钩失败无 API 可补救；进程退出时系统会移除 LL 钩子
                }
            }
        }

        /// <summary>
        /// 消息泵线程主体：装钩 → GetMessage 循环（LL 钩子回调在装钩线程的
        /// 消息泵中被派发）→ 退出时摘钩。
        /// </summary>
        private void PumpCore()
        {
            _pumpThreadId = GetCurrentThreadId();
            try
            {
                // hMod 传主模块句柄（老程序即用 GetModuleHandle(主模块名)），threadId=0 全局监听
                IntPtr module = GetModuleHandleW(null);
                _hook = SetWindowsHookExW(WH_KEYBOARD_LL, _hookProc, module, 0);
                if (_hook == IntPtr.Zero)
                {
                    _installError = new Win32Exception(Marshal.GetLastWin32Error(),
                        "SetWindowsHookEx(WH_KEYBOARD_LL) 安装失败");
                }
            }
            catch (Exception ex)
            {
                _installError = ex;
            }
            finally
            {
                _installSignaled?.Set();
            }

            if (_hook != IntPtr.Zero)
            {
                // 消息泵：GetMessage 返回 0=WM_QUIT，-1=错误（跳出）
                while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }

            UnhookIfPresent();
        }

        /// <summary>
        /// 钩子回调：旁路观察，恒 CallNextHookEx（绝不 return 1 吞键）。
        /// nCode&lt;0 直接转发；业务异常上报 Failure 但不打断按键链路。
        /// </summary>
        private int HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode == HC_ACTION && lParam != IntPtr.Zero)
            {
                try
                {
                    KBDLLHOOKSTRUCT info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if (_accumulator.Add(info.vkCode, info.scanCode, info.flags))
                    {
                        string barcode = _accumulator.Result;
                        if (barcode.Length > 0)
                        {
                            BarcodeReceived?.Invoke(barcode);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Failure?.Invoke(ex);
                }
            }
            return (int)CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        /// <summary>scanCode 低字节 → 键名（复刻老程序 GetKeyNameText(scanCode*65536)）</summary>
        private static string ResolveKeyName(int scanCodeLowByte)
        {
            StringBuilder buffer = new(255);
            return GetKeyNameText(scanCodeLowByte << 16, buffer, 255) > 0
                ? buffer.ToString()
                : string.Empty;
        }

        /// <summary>
        /// CapsLock 状态。用 GetAsyncKeyState 的 bit0（切换位）而非老程序的
        /// GetKeyboardState：钩子回调跑在本监听线程上，线程本地键盘态不可靠。
        /// </summary>
        private static bool IsCapsLockOn() => (GetAsyncKeyState(VK_CAPITAL) & 1) != 0;

        #region P/Invoke
        private delegate int HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public int vkCode;
            public int scanCode;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [DllImport("user32.dll")]
        private static extern int GetKeyNameText(int lParam, StringBuilder lpString, int nSize);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        #endregion
    }
}
