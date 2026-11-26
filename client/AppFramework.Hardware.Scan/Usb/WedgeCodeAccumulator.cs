// ============================================================================
//  文件：WedgeCodeAccumulator.cs
//  说明：USB 键盘仿真扫码枪的拼码状态机（纯逻辑，可脱离 Windows 单测）。
//        逐项复刻老程序 ScanUtilsControl.dll 内 ScanerCodes 的已验证语义：
//        - WH_KEYBOARD_LL 的 flags 字段 bit7(0x80, LLKHF_UP) 为松开标志，
//          故按下/松开用 flags<128 / flags>=128 区分（老程序据此不会双倍累加）；
//        - 相邻按键事件间隔 < burstMs（调用方给，现取 100ms）视为一次连续爆发（扫码枪出码），
//          超过则重开一个新的结果缓冲；
//        - 字符来源：GetKeyNameText(scanCode<<16) 长度为 1 的键名，
//          按 CapsLock 与当前 Shift 按下态换算字符（ShiftChar）；
//        - Alt+延长键名（如 Numpad x）序列在 Alt 松开时按 GB2312 十六进制解码追加
//          （老程序用于扫码枪的 Alt 码中文出码）；
//        - 触发条件：vkCode==VK_RETURN 且 flags>0（扩展 Enter 按下，或任意 Enter 的
//          松开事件 flags>=0x80）且当前缓冲非空 → 一个完整条码。
//        与老实现唯一差异：同一爆发内 Enter 的 down/up 只触发一次（老实现按扩展
//        Enter 配置会双抛；此处以"已消费"标志收敛，不影响标准 Enter 收尾的单次触发）。
// ============================================================================

using System.Text;
using System.Text.RegularExpressions;

namespace AppFramework.Hardware.Scan.Usb
{
    /// <summary>
    /// 键盘仿真扫码枪拼码状态机。仅允许在单一监听线程上驱动（钩子回调线程）。
    /// </summary>
    internal sealed class WedgeCodeAccumulator
    {
        /// <summary>VK_RETURN</summary>
        internal const int VkReturn = 0x0D;

        /// <summary>LLKHF_UP：低层键盘钩子 flags 的"松开"位</summary>
        internal const int LlkhfUp = 0x80;

        private static readonly char[] TrimChars = [' ', '\0'];

        static WedgeCodeAccumulator()
        {
            // .NET（Core/5+）不再内置 GB2312(936) 等 ANSI 码页，Alt 码中文出码需先注册
            // CodePages 提供程序；重复注册幂等，失败不影响 ASCII 主路径。
            try
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            }
            catch (Exception)
            {
                // 注册失败时 Alt 解码分支在 AppendAltCodes 内部静默降级
            }
        }

        private readonly int _burstMs;
        private readonly Func<int, string> _resolveKeyName;
        private readonly Func<DateTime> _clock;
        private readonly Func<bool> _capsLock;

        private readonly List<int> _down = [];   // 当前按下键的 vkCode 集合（组合键状态）
        private readonly List<string> _alt = []; // Alt 按下期间累积的键名
        private readonly StringBuilder _current = new();

        private DateTime _last;
        private bool _started;   // 是否已有过按键事件
        private bool _consumed;  // 当前缓冲是否已作为条码抛出（防同一次 Enter 的 down/up 双触发）

        /// <param name="burstMs">连续输入判定的最大键间隔（毫秒）：老程序为 ts=500，现由调用方收敛到 100 以免人工快打被误判为出码</param>
        /// <param name="resolveKeyName">scanCode(低字节) → 键名 解析（Windows 侧为 GetKeyNameText；测试注入替身）</param>
        /// <param name="clock">时间源（测试注入替身）</param>
        /// <param name="capsLock">CapsLock 当前是否点亮（测试注入替身）</param>
        internal WedgeCodeAccumulator(
            int burstMs,
            Func<int, string> resolveKeyName,
            Func<DateTime>? clock = null,
            Func<bool>? capsLock = null)
        {
            _burstMs = burstMs;
            _resolveKeyName = resolveKeyName;
            _clock = clock ?? (static () => DateTime.Now);
            _capsLock = capsLock ?? (static () => false);
        }

        /// <summary>当前爆发已累计的条码文本（已 Trim）。供触发时取结果。</summary>
        internal string Result => _current.ToString().Trim(TrimChars);

        /// <summary>
        /// 喂入一个低层键盘事件。
        /// </summary>
        /// <param name="vkCode">虚拟键码</param>
        /// <param name="scanCode">硬件扫描码（内部仅取低字节参与键名解析，与老实现一致）</param>
        /// <param name="flags">KBDLLHOOKSTRUCT.flags（bit7=松开）</param>
        /// <returns>true 表示本事件收尾了一个完整条码（调用方随后读取 <see cref="Result"/>）</returns>
        internal bool Add(int vkCode, int scanCode, int flags)
        {
            DateTime now = _clock();

            // 爆发分组：首个事件，或距上一事件超过间隔 → 重开缓冲
            if (!_started || (now - _last).TotalMilliseconds >= _burstMs)
            {
                _current.Clear();
                _consumed = false;
                _alt.Clear();
                _started = true;
            }
            _last = now;

            bool keyDown = (flags & LlkhfUp) == 0;

            // 组合键状态维护（先更新后计算，与老实现顺序一致）
            if (keyDown)
            {
                if (!_down.Contains(vkCode))
                {
                    _down.Add(vkCode);
                }
            }
            else if (_down.Contains(vkCode))
            {
                _down.Remove(vkCode);
            }

            // 触发判定：Enter 且 flags>0（扩展 Enter 的按下，或任意 Enter 的松开）且缓冲非空且未消费
            if (vkCode == VkReturn && flags > 0 && !_consumed && Result.Length > 0)
            {
                _consumed = true;
                return true;
            }

            if (keyDown)
            {
                string key = _resolveKeyName(scanCode & 0xFF);
                if (key.Length == 0)
                {
                    return false;
                }
                if (key.Length == 1)
                {
                    // 单字符键名：按 CapsLock/Shift 状态换算后追加
                    _current.Append(ShiftChar(key[0], IsShift, _capsLock()));
                }
                else if (IsAlt)
                {
                    // Alt 码路径：记录非单字符键名（如 Numpad x），Alt 松开时统一解码
                    _alt.Add(key);
                }
            }
            else if (vkCode == 164 || vkCode == 165)
            {
                // Alt 松开：不依赖键名解析，直接解码本次 Alt 码序列
                AppendAltCodes();
            }

            return false;
        }

        private bool IsShift => _down.Contains(160) || _down.Contains(161);
        private bool IsAlt => _down.Contains(164) || _down.Contains(165);

        /// <summary>Alt 松开：把 Alt 期间记录的键名中的数字串当作 GB2312 十六进制解码追加（老程序 Alt 码中文出码路径）</summary>
        private void AppendAltCodes()
        {
            if (_alt.Count == 0)
            {
                return;
            }
            try
            {
                string composite = Regex.Replace(string.Concat(_alt), @"[^0-9]+", "");
                if (composite.Length > 0)
                {
                    string hex = Convert.ToInt32(composite, 10).ToString("x");
                    if (hex.Length % 2 == 1)
                    {
                        hex = "0" + hex;
                    }
                    string percent = Regex.Replace(hex, @"([0-9a-f]{2})", "%$1");
                    _current.Append(System.Web.HttpUtility.UrlDecode(percent, Encoding.GetEncoding(936)));
                }
            }
            catch (Exception)
            {
                // Alt 码序列不合法（溢出/畸形）时静默丢弃本组，绝不让钩子回调抛出
            }
            finally
            {
                _alt.Clear();
            }
        }

        /// <summary>
        /// 键名 → 输出字符换算（复刻老程序 ShiftChar：CapsLock 决定基准大小写，
        /// Shift 按下时对字母换大小写、对符号区做上档映射）。
        /// </summary>
        internal static char ShiftChar(char k, bool isShiftDown, bool capslock)
        {
            char chr = (capslock ? char.ToUpper(k) : char.ToLower(k));
            if (isShiftDown)
            {
                if (chr is >= 'a' and <= 'z')
                {
                    chr = (char)(chr - 32);
                }
                else if (chr is >= 'A' and <= 'Z')
                {
                    chr = (char)(chr + 32);
                }
                else
                {
                    const string Lower = "`1234567890-=[];',./";
                    const string Upper = "~!@#$%^&*()_+{}:\"<>?";
                    int index = Lower.IndexOf(chr);
                    if (index >= 0)
                    {
                        return Upper[index];
                    }
                }
            }
            return chr;
        }
    }
}
