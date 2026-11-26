using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using AppFramework.Hardware.Instrument.TH9110;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// TH9110 传输层协议级行为断言（执行计划工作流 A，A6-4）。
///
/// 为什么值得测：传输层承载三条与仪表约定绑定的协议事实，任一错误都表现为
/// 「现场莫名读不到结果」，且很难在实机上排查：
///  ① NL 结束符分帧 + 回显过滤行前缀匹配（仪表可能未开字符回显，
///     不得按固定字符数吞响应；见 G4-TH9110 实机回归组）；
///  ② 单查询等待槽——有查询在等时数据行交给查询方，否则以 DataReceived 主动帧上报
///     （测试结束自动返回的结果帧走事件路径）；
///  ③ 超时/关闭语义——超时抛 TimeoutException，且超时后到达的行转主动帧不丢失。
/// 经 internal 注入流接缝（<c>Th9110Transport(Stream)</c>）建立纯内存「假仪器」，
/// 不建物理连接、不依赖串口/TCP 硬件（经 TH9110 工程 InternalsVisibleTo 开放）。
/// </summary>
public sealed class Th9110TransportTests
{
    private const string IdentityCommand = "*IDN?";

    [Fact]
    public async Task QueryAsync_SkipsEcho_AndReturnsResponseLine()
    {
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);

        Task<string> query = transport.QueryAsync(IdentityCommand, TimeSpan.FromSeconds(3));
        await instrument.WaitForSentAsync(IdentityCommand + "\n");
        instrument.EmulateEchoAndRespond(IdentityCommand, "TH9110 V1.0");

        Assert.Equal("TH9110 V1.0", await query);
    }

    [Fact]
    public async Task QueryAsync_AssemblesSplitFrame_AndIgnoresCarriageReturn()
    {
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);

        Task<string> query = transport.QueryAsync(IdentityCommand, TimeSpan.FromSeconds(3));
        await instrument.WaitForSentAsync(IdentityCommand + "\n");

        // 回显与响应拆成多个块到达，响应中间夹 CR：行 = LF 分帧、CR 忽略、跨包累积
        instrument.SendFromInstrument(IdentityCommand + "\nTH91");
        instrument.SendFromInstrument("10 V1\r.0\n");

        Assert.Equal("TH9110 V1.0", await query);
    }

    [Fact]
    public async Task QueryAsync_PendingQuery_TakesLine_WithoutDataReceivedEvent()
    {
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);
        ConcurrentQueue<string> received = [];
        transport.DataReceived += (_, e) => received.Enqueue(e.Data);

        Task<string> query = transport.QueryAsync(IdentityCommand, TimeSpan.FromSeconds(3));
        await instrument.WaitForSentAsync(IdentityCommand + "\n");
        instrument.EmulateEchoAndRespond(IdentityCommand, "TH9110 V1.0");

        Assert.Equal("TH9110 V1.0", await query);
        await Task.Delay(100); // 留出驱动时间：若错误分流到主动帧事件，应已可见
        Assert.Empty(received);
    }

    [Fact]
    public async Task DataReceivedEvent_ReportsUnsolicitedResultFrame()
    {
        // 测试结束自动返回的结果帧：无查询在等时经事件上报（模块侧订阅此路径收结果）
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.DataReceived += (_, e) => received.TrySetResult(e.Data);

        const string frame = "STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;";
        instrument.SendFromInstrument(frame + "\n");

        Assert.Equal(frame, await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task DataReceivedEvent_SplitsMultipleLines_AndDropsEmptyLine()
    {
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);
        ConcurrentQueue<string> received = [];
        transport.DataReceived += (_, e) => received.Enqueue(e.Data);

        instrument.SendFromInstrument("line1\n\nline2\n");

        await WaitUntilAsync(() => received.Count == 2);
        Assert.Equal(["line1", "line2"], received.ToArray());
    }

    [Fact]
    public async Task SendAsync_CompletesWithoutResponse_AndConsumesEcho()
    {
        // 触发命令（FUNC:START）仪表不回响应：SendAsync 立即完成，回显字符被吞掉不构成事件
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);
        ConcurrentQueue<string> received = [];
        transport.DataReceived += (_, e) => received.Enqueue(e.Data);

        await transport.SendAsync("FUNC:START");
        await instrument.WaitForSentAsync("FUNC:START\n");
        instrument.SendFromInstrument("FUNC:START\n");

        await Task.Delay(100);
        Assert.Empty(received);
    }

    [Fact]
    public async Task QueryAsync_NoResponse_ThrowsTimeoutException()
    {
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);

        Task<string> query = transport.QueryAsync(IdentityCommand, TimeSpan.FromMilliseconds(150));
        await instrument.WaitForSentAsync(IdentityCommand + "\n");

        await Assert.ThrowsAsync<TimeoutException>(() => query);
    }

    [Fact]
    public async Task QueryAsync_LineArrivingAfterTimeout_BecomesUnsolicitedFrame()
    {
        // 超时后到达的响应不得丢失：转为主动帧上报（评审承诺的协议语义）
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.DataReceived += (_, e) => received.TrySetResult(e.Data);

        Task<string> query = transport.QueryAsync(IdentityCommand, TimeSpan.FromMilliseconds(150));
        await instrument.WaitForSentAsync(IdentityCommand + "\n");
        await Assert.ThrowsAsync<TimeoutException>(() => query);

        instrument.EmulateEchoAndRespond(IdentityCommand, "TH9110 V1.0");

        Assert.Equal("TH9110 V1.0", await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task QueryAsync_AfterClose_ThrowsInvalidOperation()
    {
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);

        await transport.CloseAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.QueryAsync(IdentityCommand, TimeSpan.FromSeconds(1)));
    }

    // ---- G4-TH9110 连接超时修复回归护栏（实机日志 Log20261016.txt 证实）：
    // 现场仪表未开字符回显，旧实现按「命令长度+1」固定吞字符当回显，
    // 把响应开头吃掉——*IDN? 只剩半截「i,TH9110,Ver 1.39」（所以“查得到信息”），
    // TRGMODE? 的响应「2」整行被吞 → 握手 2/3 固定超时“连接会超时”。----

    [Fact]
    public async Task QueryAsync_NoEchoDevice_ReturnsFullResponse_Untruncated()
    {
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);

        Task<string> query = transport.QueryAsync(IdentityCommand, TimeSpan.FromSeconds(3));
        await instrument.WaitForSentAsync(IdentityCommand + "\n");
        instrument.SendFromInstrument("Tonghui,TH9110,Ver 1.39\n"); // 无回显，直接回响应

        Assert.Equal("Tonghui,TH9110,Ver 1.39", await query);
    }

    [Fact]
    public async Task QueryAsync_NoEchoDevice_ShortResponse_DoesNotTimeout()
    {
        // 实机主案：TRGMODE? 响应仅 1 字符，旧配额（跳 20 字符）把它整个吞掉致超时
        const string cmd = "SYSTem:MEA:TRGMODE?";
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);

        Task<string> query = transport.QueryAsync(cmd, TimeSpan.FromSeconds(3));
        await instrument.WaitForSentAsync(cmd + "\n");
        instrument.SendFromInstrument("2\n");

        Assert.Equal("2", await query);
    }

    [Fact]
    public async Task QueryAsync_EchoWithoutNewLine_StripsPrefixAndReturnsRemainder()
    {
        // 变体容错：仪表回显命令但不回显 NL 时，回显与响应粘连成一行 → 剥前缀后交付
        await using FakeInstrumentStream instrument = new();
        using Th9110Transport transport = new(instrument);

        Task<string> query = transport.QueryAsync(IdentityCommand, TimeSpan.FromSeconds(3));
        await instrument.WaitForSentAsync(IdentityCommand + "\n");
        instrument.SendFromInstrument(IdentityCommand + "Tonghui\n");

        Assert.Equal("Tonghui", await query);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("等待条件超时");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>
    /// 假仪器双向流：写入（上位机 → 仪器）收集到 <see cref="SentText"/> 供断言；
    /// 读取（仪器 → 上位机）从无界通道取块，由测试经 <see cref="SendFromInstrument"/> 注入，
    /// 模拟仪表逐字符回显 + NL 分帧的字节流（纯内存，无物理连接）。
    /// </summary>
    private sealed class FakeInstrumentStream : Stream
    {
        private readonly Channel<byte[]> _fromInstrument = Channel.CreateUnbounded<byte[]>();
        private readonly List<byte> _toInstrument = [];
        private byte[]? _current;
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            while (_current is null || _offset >= _current.Length)
            {
                _current = await _fromInstrument.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                _offset = 0;
            }

            int count = System.Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return count;
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            lock (_toInstrument)
            {
                _toInstrument.AddRange(buffer.ToArray());
            }

            return ValueTask.CompletedTask;
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>上位机已写入仪器的全部文本（协议为 ASCII）</summary>
        public string SentText
        {
            get
            {
                lock (_toInstrument)
                {
                    return Encoding.ASCII.GetString([.. _toInstrument]);
                }
            }
        }

        /// <summary>注入仪器 → 上位机的字节块</summary>
        public void SendFromInstrument(string text)
            => _fromInstrument.Writer.TryWrite(Encoding.ASCII.GetBytes(text));

        /// <summary>模拟仪表行为：回显命令 + NL，随后返回一行响应</summary>
        public void EmulateEchoAndRespond(string command, string responseLine)
            => SendFromInstrument(command + "\n" + responseLine + "\n");

        /// <summary>等待命令文本写入（QueryAsync/SendAsync 先登记回显匹配命令再写流，写达即已就位）</summary>
        public async Task WaitForSentAsync(string expected, int timeoutMs = 3000)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!SentText.Contains(expected, StringComparison.Ordinal))
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException($"未等到命令写入：{expected}（实际：{SentText}）");
                }

                await Task.Delay(10).ConfigureAwait(false);
            }
        }
    }
}
