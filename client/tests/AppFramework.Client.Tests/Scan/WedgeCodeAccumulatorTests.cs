// ============================================================================
//  文件：WedgeCodeAccumulatorTests.cs
//  说明：USB 键盘仿真扫码枪拼码状态机回归测试（配对修复 G4-USB）。
//        护栏缺陷：
//        1) 旧移植版把 keyup（flags>=0x80）也当按键累加/误判来源 → 本组断言
//           keyup 不产生字符、只参与触发与组合键收敛；
//        2) 触发判据须与老程序 ScanUtilsControl.dll 一致：
//           vkCode==Enter 且 flags>0 且缓冲非空（标准 Enter 的 keyup，或
//           扩展 Enter 的 keydown 均可触发），且同一次爆发只抛一次；
//        3) 超过爆发间隔重开缓冲（慢速人工打字不会拼成条码）；生产阈值已从老程序的
//           500ms 收敛到 100ms（否则现场用实体键盘快速录入+回车会被当成整串出码），
//           两个默认值的一致性由 ProductionInterval 用例钉住。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Scan.Usb;

namespace AppFramework.Client.Tests.Scan;

/// <summary>
/// <see cref="WedgeCodeAccumulator"/> 纯逻辑测试：注入键名解析/时钟/CapsLock 替身，
/// 不依赖 Windows 钩子。scanCode 约定：0x1E→A、0x30→B、0x2E→C、0x02→1、0x1C→Enter。
/// </summary>
public sealed class WedgeCodeAccumulatorTests
{
    private const int ScanA = 0x1E;
    private const int ScanB = 0x30;
    private const int ScanC = 0x2E;
    private const int Scan1 = 0x02;
    private const int ScanEnter = 0x1C;
    private const int VkReturn = 0x0D;
    private const int VkLShift = 160;
    private const int VkLAlt = 164;
    private const int Up = 0x80; // LLKHF_UP

    /// <summary>可拨时钟：每次 Add 取一个预设时间点</summary>
    private sealed class Harness
    {
        private readonly Queue<DateTime> _times = new();
        private readonly Dictionary<int, string> _names = [];
        private bool _caps;

        public WedgeCodeAccumulator Acc { get; }

        public Harness(int burstMs = 500)
        {
            Acc = new WedgeCodeAccumulator(burstMs,
                scan => _names.TryGetValue(scan, out string? n) ? n : string.Empty,
                clock: () => _times.Count > 0 ? _times.Dequeue() : DateTime.MinValue,
                capsLock: () => _caps);
        }

        public Harness Name(int scan, string name)
        {
            _names[scan] = name;
            return this;
        }

        public Harness Caps(bool value)
        {
            _caps = value;
            return this;
        }

        public void At(int ms) => _times.Enqueue(new DateTime(2026, 1, 1).AddMilliseconds(ms));

        public bool Add(int vk, int scan, int flags)
        {
            At(_lastMs);
            return Acc.Add(vk, scan, flags);
        }

        private int _lastMs;
        public void Advance(int ms) => _lastMs += ms;
    }

    private static Harness DefaultNames() => new Harness()
        .Name(ScanA & 0xFF, "A")
        .Name(ScanB & 0xFF, "B")
        .Name(ScanC & 0xFF, "C")
        .Name(Scan1 & 0xFF, "1")
        .Name(ScanEnter & 0xFF, "Enter");

    private static void KeyDown(Harness h, int vk, int scan) { h.Advance(10); h.Add(vk, scan, 0); }
    private static void KeyUp(Harness h, int vk, int scan) { h.Advance(1); h.Add(vk, scan, Up); }

    [Fact]
    public void KeyUp_DoesNotAppendCharacter_NoDoubling()
    {
        // 护栏缺陷1：keydown+keyup 只累加一次（旧缺陷会双倍 "AABBCC"）
        Harness h = DefaultNames();
        KeyDown(h, 0x1E, ScanA);
        KeyUp(h, 0x1E, ScanA);
        Assert.Equal("a", h.Acc.Result); // 无 Caps 无 Shift：GetKeyNameText "A" → 小写
    }

    [Fact]
    public void FastBurst_StandardEnterUp_FiresOnce_WithFullBarcode()
    {
        Harness h = DefaultNames();
        KeyDown(h, 0x1E, ScanA); KeyUp(h, 0x1E, ScanA);
        KeyDown(h, 0x30, ScanB); KeyUp(h, 0x30, ScanB);
        KeyDown(h, 0x2E, ScanC); KeyUp(h, 0x2E, ScanC);

        h.Advance(10);
        Assert.False(h.Add(VkReturn, ScanEnter, 0)); // 标准 Enter keydown（flags=0）不触发
        h.Advance(1);
        Assert.True(h.Add(VkReturn, ScanEnter, Up)); // Enter keyup（flags>=0x80>0）触发
        Assert.Equal("abc", h.Acc.Result);

        h.Advance(1);
        Assert.False(h.Add(VkReturn, ScanEnter, Up)); // 同一次爆发内不重复抛（护栏缺陷2）
    }

    [Fact]
    public void ExtendedEnter_DownFiresOnce_UpDoesNotRefire()
    {
        // 扫码枪发小键盘 Enter（扩展，flags=1）：keydown 即触发，keyup 不双抛
        Harness h = DefaultNames();
        KeyDown(h, 0x1E, ScanA); KeyUp(h, 0x1E, ScanA);

        h.Advance(10);
        Assert.True(h.Add(VkReturn, ScanEnter, 0x01)); // 扩展 Enter keydown：flags>0 触发
        h.Advance(1);
        Assert.False(h.Add(VkReturn, ScanEnter, Up | 0x01)); // 其 keyup 不再触发
    }

    [Fact]
    public void Enter_OnEmptyBuffer_DoesNotFire()
    {
        Harness h = DefaultNames();
        h.Advance(10);
        Assert.False(h.Add(VkReturn, ScanEnter, Up));
        h.Advance(50);
        Assert.False(h.Add(VkReturn, ScanEnter, Up));
    }

    [Fact]
    public void SlowTyping_BeyondBurstInterval_ResetsBuffer()
    {
        // 护栏缺陷3：超过爆发间隔的人工慢打字不与前文拼成条码（本用例沿用 500ms 替身间隔）
        Harness h = DefaultNames();
        KeyDown(h, 0x1E, ScanA); KeyUp(h, 0x1E, ScanA);
        KeyDown(h, 0x30, ScanB); KeyUp(h, 0x30, ScanB);

        h.Advance(600); // 超过爆发间隔
        KeyDown(h, 0x2E, ScanC); KeyUp(h, 0x2E, ScanC);
        h.Advance(10);
        Assert.True(h.Add(VkReturn, ScanEnter, Up));
        Assert.Equal("c", h.Acc.Result); // 只含新一段内容
    }

    [Fact]
    public void ProductionInterval_DefaultsTo100Ms_AndMatchesConfig()
    {
        // 现场缺陷：ts=500 足以把人工快打的整串字符连成一次出码 → 默认阈值收敛到 100ms。
        // 监听器常量与配置项默认值必须一致，否则设置页显示的初值与真实行为不符。
        Assert.Equal(100, KeyboardWedgeHookListener.DefaultBurstIntervalMs);
        Assert.Equal(KeyboardWedgeHookListener.DefaultBurstIntervalMs, new ScanInstanceConfig().WedgeBurstIntervalMs);
    }

    [Fact]
    public void ScannerBurst_WithinProductionInterval_StillFiresFullBarcode()
    {
        // 收紧阈值后不能漏判：枪出码的逐事件间隔在十几毫秒内，仍须整串抛出
        Harness h = ProductionHarness();
        KeyDown(h, 0x1E, ScanA); KeyUp(h, 0x1E, ScanA);
        KeyDown(h, 0x30, ScanB); KeyUp(h, 0x30, ScanB);
        KeyDown(h, 0x2E, ScanC); KeyUp(h, 0x2E, ScanC);
        h.Advance(10);
        Assert.False(h.Add(VkReturn, ScanEnter, 0));
        h.Advance(1);
        Assert.True(h.Add(VkReturn, ScanEnter, Up));
        Assert.Equal("abc", h.Acc.Result);
    }

    [Fact]
    public void SlowScannerGun_80MsCharDelay_StillFiresAtProductionInterval()
    {
        // 枪端把字符间隔配到 80ms（已算很慢）时，逐事件间隔仍 < 100ms → 不得漏判
        Harness h = ProductionHarness();
        foreach ((int vk, int scan) in new[] { (0x1E, ScanA), (0x30, ScanB) })
        {
            h.Advance(10); h.Add(vk, scan, 0);
            h.Advance(10); h.Add(vk, scan, Up);
            h.Advance(60);
        }
        h.Advance(10);
        Assert.False(h.Add(VkReturn, ScanEnter, 0));
        h.Advance(10);
        Assert.True(h.Add(VkReturn, ScanEnter, Up));
        Assert.Equal("ab", h.Acc.Result);
    }

    [Fact]
    public void ManualTyping_AtProductionInterval_DoesNotFireWholeString()
    {
        // 手打时序（按住 120ms + 换键 150ms）每步都跨过 100ms 阈值：缓冲逐事件重开，
        // 既攒不起整串字符，最后的回车也不会在缓冲非空时触发
        // ——这正是现场“人工快打被误判为扫码”的反例（旧 500ms 阈值下会整串出码）。
        Harness h = ProductionHarness();
        foreach ((int vk, int scan) in new[] { (0x1E, ScanA), (0x30, ScanB), (0x2E, ScanC) })
        {
            h.Advance(120); h.Add(vk, scan, 0);
            Assert.Equal(1, h.Acc.Result.Length); // 按下只留下当前一个键
            h.Advance(150); h.Add(vk, scan, Up);
            Assert.Equal(string.Empty, h.Acc.Result); // 松开时缓冲已重开清空
        }

        h.Advance(120);
        Assert.False(h.Add(VkReturn, ScanEnter, 0)); // Enter keydown（flags=0）本就不触发
        h.Advance(1);
        Assert.False(h.Add(VkReturn, ScanEnter, Up)); // Enter keyup：缓冲空 → 不触发
    }

    /// <summary>生产阈值下的拼码替身（间隔取监听器默认值，与现场行为对齐）</summary>
    private static Harness ProductionHarness() => new Harness(KeyboardWedgeHookListener.DefaultBurstIntervalMs)
        .Name(ScanA & 0xFF, "A")
        .Name(ScanB & 0xFF, "B")
        .Name(ScanC & 0xFF, "C")
        .Name(ScanEnter & 0xFF, "Enter");

    [Fact]
    public void Shift_UppercasesLetter_And_MapsSymbol()
    {
        Harness h = DefaultNames();
        // shift + A → 大写 A
        KeyDown(h, VkLShift, 0x2A);
        KeyDown(h, 0x1E, ScanA); KeyUp(h, 0x1E, ScanA);
        KeyUp(h, VkLShift, 0x2A);
        Assert.Equal("A", h.Acc.Result);

        // shift + 1 → '!'
        KeyDown(h, VkLShift, 0x2A);
        KeyDown(h, 0x02, Scan1); KeyUp(h, 0x02, Scan1);
        KeyUp(h, VkLShift, 0x2A);
        Assert.Equal("A!", h.Acc.Result);
    }

    [Fact]
    public void CapsLock_LetterIsUppercase_WithoutShift()
    {
        Harness h = DefaultNames();
        h.Caps(true);
        KeyDown(h, 0x1E, ScanA); KeyUp(h, 0x1E, ScanA);
        Assert.Equal("A", h.Acc.Result); // 老语义：Caps 开时以键名大写为基准
    }

    [Fact]
    public void AltNumpadSequence_DecodesAsGb2312_OnAltUp()
    {
        // 老程序 Alt 码中文出码路径：Alt 期间记录的键名数字串按十六进制 GB2312 解码
        Harness h = DefaultNames();
        h.Name(0x4F, "Numpad 6"); // alt+num6, alt+num5 → "65" → 0x41 → 'A'
        h.Name(0x4E, "Numpad 5");

        KeyDown(h, VkLAlt, 0x38);
        KeyDown(h, 0x4F, 0x4F); KeyUp(h, 0x4F, 0x4F);
        KeyDown(h, 0x4E, 0x4E); KeyUp(h, 0x4E, 0x4E);
        KeyUp(h, VkLAlt, 0x38); // Alt 松开触发解码

        Assert.Equal("A", h.Acc.Result);
    }

    [Fact]
    public void ShiftChar_SymbolMapping_MatchesOldTable()
    {
        Assert.Equal('!', WedgeCodeAccumulator.ShiftChar('1', isShiftDown: true, capslock: false));
        Assert.Equal('@', WedgeCodeAccumulator.ShiftChar('2', isShiftDown: true, capslock: false));
        Assert.Equal('>', WedgeCodeAccumulator.ShiftChar('.', isShiftDown: true, capslock: false)); // 老表：'.'→'>'，'/'→'?'
        Assert.Equal('1', WedgeCodeAccumulator.ShiftChar('1', isShiftDown: false, capslock: false));
    }
}
