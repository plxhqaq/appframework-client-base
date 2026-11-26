// ============================================================================
//  文件：Fy072UdpCollector.cs
//  说明：FY072 采集盒子 NET UDP 实时数据采集器（自 ForceDisplacementBoxTool
//        的 NetUdpTool.cs 移植，协议语义保持不变）。
//        - 帧格式：AA 55 FF [帧长L] [帧长H] [CMD] [Data...] [Crc_L] [Crc_H]
//        - 帧长为整帧总长度(小端)；CRC-16/MODBUS(多项式 0x8005，初值 0xFFFF，反转)。
//        - CMD 0x04=写参数 / 0x06=写参数响应 / 0x12=控制命令 / 0x13=控制响应 / 0x10=实时数据输出。
//        继承 <see cref="DataCollectorBase{TOutput}"/> 接入数据采集框架与统一硬件抽象：
//        连接/断开走 HardwareDeviceBase 模板（OnConnectCoreAsync/OnDisconnectCoreAsync）。
//        本机同一 (LocalIp,LocalPort) 的监听 socket 由 <see cref="UdpEndpointHub"/> 共享（一 ip 端口一 socket），
//        Hub 单一接收循环按帧来源端点 (IP,Port)==(DeviceIp,DevicePort) 精确路由到本采集器后，解析 0x10
//        实时帧调用 PublishAsync 发布 DataCollectorRecord&lt;RealtimeDataFrame&gt;，经管道适配器送入事件总线。
// ============================================================================

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Threading.Channels;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.FY072.Models;
using AppFramework.Hardware.DataAcquisition.FY072.Plugins;
using AppFramework.Hardware.DataAcquisition.Models;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Hardware.DataAcquisition.FY072;

/// <summary>
/// FY072 采集盒 UDP 实时数据采集器。
/// 监听设备上报的实时数据（CMD 0x10：重量 + 编码器 24 位有符号采样组），
/// 并提供写参数 / 控制命令下发能力（TCS 等待 ACK）。
/// </summary>
public sealed class Fy072UdpCollector : DataCollectorBase<RealtimeDataFrame>
{
    private readonly Fy072UdpOptions _options;
    // 本机同一 (LocalIp,LocalPort) 由 UdpEndpointHub 只开一个 socket；采集器持有其在共享端点上的来源订阅，
    // 接收循环/帧校验/来源路由均在 Hub 侧完成，采集器只处理"已匹配到本设备来源"的帧。
    private UdpSubscription? _subscription;
    private IPEndPoint? _deviceEp;
    private DateTime _lastRuntimeErrorLogAt;

    // F6：在途请求表由单槽 _pendingAck 改为按 ACK 命令码索引的多槽字典——
    // FY072 协议支持不同类型命令并发在途，多槽使各命令各自拿到自己的 ACK、互不覆盖；
    // finally 只移除自己的键并校验引用相等（见 SendAndWaitAckAsync）。
    private readonly ConcurrentDictionary<byte, TaskCompletionSource<byte[]>> _pendingAcks = new();
    // F6：累计等待 ACK 超时次数（指标，超时即自增并写入设备日志）
    private int _ackTimeoutCount;

    // 原始值快照缓存（未经换算直出，供功能窗口采集页；与发布到总线的换算后值并行）
    private readonly object _rawLock = new();
    private RealtimeSample[]? _latestRawSamples;
    private DateTimeOffset _latestRawAt;
    private double? _rawSampleRateHz;
    private DateTime _lastRawFrameUtc;

    // 发布解耦：接收循环把实时帧非阻塞投入此通道，由独立 pump 任务串行 await 慢管道（换算+总线），
    // 使 udp.ReceiveAsync 循环不被 PublishAsync 背压卡住 → 随后到达的控制/写参数 ACK 能及时取出派发，
    // 消除设备清零/写上下限"等待响应超时"（老工具无慢管道内联 await 故无此现象）。
    private Channel<DataCollectorRecord<RealtimeDataFrame>>? _publishChannel;
    private CancellationTokenSource? _publishCts;

    /// <summary>通讯收发日志</summary>
    public event EventHandler<string>? Log;

    /// <summary>收到写参数/控制命令响应</summary>
    public event EventHandler<UdpAckFrame>? AckReceived;

    /// <param name="options">UDP 通道配置</param>
    public Fy072UdpCollector(Fy072UdpOptions options)
        : base((options ?? throw new ArgumentNullException(nameof(options))).Name,
               HardwareDeviceTypes.Fy072,
               Fy072CollectorPlugin.Instance.DisplayNameKey)
    {
        _options = options;
    }

    /// <summary>本地监听端点（未启动时为 null）</summary>
    public IPEndPoint? LocalEndPoint { get; private set; }

    /// <summary>UDP 无连接无法主动探活，按最近有效帧接收时间判数据新鲜度（无上行即判离线）</summary>
    public override HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.DataFreshness;

    /// <summary>链路探测帧命令码（无副作用约定：设备侧未实现则忽略；模拟器收到后注册对端并开始上行）</summary>
    private const byte CmdM2SLinkProbe = 0x20;

    private TaskCompletionSource<bool>? _firstFrameTcs;

    #region 生命周期

    /// <summary>
    /// 连接核心逻辑：经 <see cref="UdpEndpointHub"/> 取本机 (LocalIp,LocalPort) 的唯一共享 socket 并按
    /// (DeviceIp, DevicePort) 认领本设备来源后，必须在 <see cref="Fy072UdpOptions.ConnectProbeTimeoutMs"/>
    /// 内收到**来自该来源**的有效上行帧才判连接成功——绑定成功不代表设备存在，不得无条件下报成功。
    /// 前半段窗口未收到时经共享 socket 向设备端点发一帧无副作用链路探测（0x20）激活周期上报（兼容仅回应后
    /// 才上行的设备/模拟器）；超时未收到则释放订阅并返回连接失败。
    /// LocalIp 不可用（本机无该网卡地址）时由 Hub 回退绑定全部网卡（仅解本地绑定失败，与设备存在性无关）。
    /// </summary>
    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        StopCore();
        _deviceEp = TryParseDeviceEndpoint();
        try
        {
            // 经共享 Hub 取本机 (LocalIp,LocalPort) 的唯一 socket，并按 (DeviceIp, DevicePort) 认领本设备来源；
            // 首个订阅该端点的采集器会惰性绑定并起单一接收循环，绑定失败在此抛出。
            _subscription = UdpEndpointHub.Subscribe(
                _options.LocalIp,
                _options.LocalPort,
                _deviceEp,
                HandleFrame,
                RaiseLog);
            LocalEndPoint = _subscription.BoundEndpoint;

            _firstFrameTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            // 启动发布解耦通道与 pump（单读单写保序），收到匹配帧只投入不等待
            _publishCts = new CancellationTokenSource();
            _publishChannel = Channel.CreateUnbounded<DataCollectorRecord<RealtimeDataFrame>>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true,
            });
            _ = Task.Run(() => PumpPublishAsync(_publishChannel.Reader, _publishCts.Token));

            RaiseLog(string.Format(LanguageManager.Instance["LOG_UdpStarted"], LocalEndPoint, _deviceEp?.ToString() ?? "(未配置对端)"));

            bool linked = await WaitForFirstFrameAsync(_firstFrameTcs.Task).ConfigureAwait(false);
            if (!linked)
            {
                RaiseLog($"等待设备上行超时（{_options.ConnectProbeTimeoutMs}ms 内未收到有效帧），判连接失败：设备不在线或地址/端口配置有误");
                AppendLog(HardwareLogLevel.Error, $"UDP 连接失败：{LocalEndPoint} → {_deviceEp?.ToString() ?? "(未配置对端)"} 无有效上行数据");
                StopCore();
                LocalEndPoint = null;
                return false;
            }

            TouchDataReceived();
            return true;
        }
        catch (Exception ex)
        {
            StopCore();
            LocalEndPoint = null;
            RaiseLog(string.Format(LanguageManager.Instance["LOG_UdpStartFail"], ex.Message));
            AppendLog(HardwareLogLevel.Error, string.Format(LanguageManager.Instance["EXC_UdpCollectorFail"], ex.Message));
            return false;
        }
    }

    /// <summary>等待首帧有效上行：前半段超时后发一帧 0x20 链路探测激活上报，再等后半段</summary>
    private async Task<bool> WaitForFirstFrameAsync(Task<bool> firstFrame)
    {
        int total = Math.Max(1000, _options.ConnectProbeTimeoutMs);
        int half = total / 2;

        if (await Task.WhenAny(firstFrame, Task.Delay(half)).ConfigureAwait(false) == firstFrame)
        {
            return true;
        }

        // 设备未主动上报：尝试探测激活（需对端端点已配置，经共享 socket 发送）
        try
        {
            UdpSubscription? sub = _subscription;
            IPEndPoint? deviceEp = _deviceEp;
            if (sub is not null && deviceEp is not null)
            {
                byte[] probe = BuildFrame(CmdM2SLinkProbe, []);
                sub.SendTo(probe, deviceEp);
                RaiseLog($"TX[{deviceEp}] 链路探测 {ToHex(probe)}");
            }
        }
        catch (Exception ex)
        {
            RaiseLog($"链路探测发送失败：{ex.Message}");
        }

        if (await Task.WhenAny(firstFrame, Task.Delay(total - half)).ConfigureAwait(false) == firstFrame)
        {
            return true;
        }
        return false;
    }

    /// <summary>解析对端端点（DeviceIp/DevicePort 无效返回 null）：非 null 时既是下行命令目标，也是 Hub 认领本设备来源端点的路由键</summary>
    private IPEndPoint? TryParseDeviceEndpoint()
        => IPAddress.TryParse(_options.DeviceIp, out IPAddress? ip) && _options.DevicePort is > 0 and < 65536
            ? new IPEndPoint(ip, _options.DevicePort)
            : null;

    /// <summary>断开核心逻辑：释放共享端点订阅（本端点最后一个订阅者时由 Hub 关闭 socket）（幂等）</summary>
    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        StopCore();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopCore();
        }
        base.Dispose(disposing);
    }

    private void StopCore()
    {
        // 释放共享端点订阅（Hub 引用计数递减；该端点最后一个订阅者离开时由其关闭 socket）。Dispose 幂等。
        if (_subscription != null)
        {
            _subscription.Dispose();
            _subscription = null;
            RaiseLog("UDP 已停止（释放共享端点订阅）");
        }
        LocalEndPoint = null;
        _firstFrameTcs = null;
        // 结束发布 pump：先 Complete 写入端让 pump 排干已投入帧，再取消令牌兜底退出
        _publishChannel?.Writer.TryComplete();
        _publishChannel = null;
        if (_publishCts != null)
        {
            _publishCts.Cancel();
            _publishCts.Dispose();
            _publishCts = null;
        }
        // F6：停止时逐个摘除在途请求并取消，避免等待方挂到超时才返回
        foreach (var kvp in _pendingAcks)
        {
            if (_pendingAcks.TryRemove(kvp.Key, out var pending))
            {
                pending.TrySetCanceled();
            }
        }
    }

    #endregion

    #region 收帧处理（由 Hub 接收线程回调）

    /// <summary>
    /// 由 <see cref="UdpEndpointHub"/> 在"来源端点精确匹配本采集器 + 帧已通过 TryValidateFrame 校验"后，
    /// 于共享接收线程回调：刷新本设备心跳新鲜度/首帧信号，再按命令码分发实时数据或 ACK。
    /// 实时帧非阻塞投入发布通道（ProcessRealtimeData 内 TryWrite），保证接收循环不被慢管道背压卡住。
    /// </summary>
    private void HandleFrame(byte cmd, byte[] data, IPEndPoint remote)
    {
        // 任意合法帧（实时数据/ACK）均证明链路存活，刷新心跳新鲜度时间戳并通知连接探测
        TouchDataReceived();
        _firstFrameTcs?.TrySetResult(true);

        try
        {
            switch (cmd)
            {
                case UdpCommand.S2M_RealtimeData:
                    ProcessRealtimeData(data, remote);
                    break;

                case UdpCommand.S2M_AckWritePar:
                case UdpCommand.S2M_AckDoCmd:
                    ProcessAck(cmd, data, remote);
                    break;
            }
        }
        catch (Exception ex)
        {
            string message = string.Format(LanguageManager.Instance["LOG_ParseException"], ex.Message, ToHex(data));
            RaiseLog(message);
            AppendRuntimeErrorThrottled(message);
        }
    }

    private void ProcessRealtimeData(byte[] data, IPEndPoint remote)
    {
        RealtimeDataFrame frame = ParseRealtimeData(data, remote);
        // 在发布（进入换算管道）前缓存原始直出帧，供采集功能页读取未换算值（同步、廉价）
        CacheRawSnapshot(frame);
        var record = new DataCollectorRecord<RealtimeDataFrame>
        {
            Source = Name,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Data = frame
        };
        // 非阻塞投入发布通道：接收循环不等待换算/总线，保证随后到达的 ACK 能被及时取出
        _publishChannel?.Writer.TryWrite(record);
    }

    /// <summary>发布 pump：串行取出接收循环投入的实时帧并 await 慢管道（换算+总线），保持发布顺序。</summary>
    private async Task PumpPublishAsync(ChannelReader<DataCollectorRecord<RealtimeDataFrame>> reader, CancellationToken token)
    {
        try
        {
            await foreach (DataCollectorRecord<RealtimeDataFrame> record in reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await PublishAsync(record, CancellationToken.None).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    RaiseLog(string.Format(LanguageManager.Instance["LOG_RecvException"], ex.Message));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消，忽略
        }
        catch (ChannelClosedException)
        {
            // 通道已关闭，正常退出
        }
    }

    /// <summary>缓存最新一帧原始采样 + 时间 + 采样率估计（帧间隔内样本数，EMA 平滑）。</summary>
    private void CacheRawSnapshot(RealtimeDataFrame frame)
    {
        RealtimeSample[]? samples = frame.Samples;
        if (samples is null || samples.Length == 0)
        {
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        lock (_rawLock)
        {
            _latestRawSamples = samples;
            _latestRawAt = DateTimeOffset.Now;
            if (_lastRawFrameUtc != default)
            {
                double dt = (nowUtc - _lastRawFrameUtc).TotalSeconds;
                if (dt > 0)
                {
                    double instant = samples.Length / dt;
                    _rawSampleRateHz = _rawSampleRateHz is null ? instant : _rawSampleRateHz * 0.7 + instant * 0.3;
                }
            }
            _lastRawFrameUtc = nowUtc;
        }
    }

    /// <summary>读取最新一帧原始值快照（取末个采样点各通道原始值；尚无数据返回 null）。</summary>
    public RawChannelSnapshot? ReadRawSnapshot()
    {
        lock (_rawLock)
        {
            if (_latestRawSamples is not { Length: > 0 } samples)
            {
                return null;
            }

            RealtimeSample last = samples[^1];
            return new RawChannelSnapshot(
                Name,
                [
                    new RawChannelValue(Fy072Channels.Encoder, last.Encoder),
                    new RawChannelValue(Fy072Channels.Weight, last.Weight),
                ],
                _latestRawAt,
                _rawSampleRateHz);
        }
    }

    /// <summary>
    /// 解析实时数据帧数据域：每组 6 字节(重量3 + 编码器3)。
    /// 独立同步方法以支持 ReadOnlySpan 零分配解析（ref struct 不可用于 async 方法）。
    /// </summary>
    private static RealtimeDataFrame ParseRealtimeData(byte[] data, IPEndPoint remote)
    {
        ReadOnlySpan<byte> span = data;
        int groupCount = span.Length / 6;
        var samples = new RealtimeSample[groupCount];
        for (int i = 0; i < groupCount; i++)
        {
            int off = i * 6;
            samples[i] = new RealtimeSample
            {
                Weight = ParseInt24(span[off], span[off + 1], span[off + 2]),
                Encoder = ParseInt24(span[off + 3], span[off + 4], span[off + 5])
            };
        }

        return new RealtimeDataFrame
        {
            Remote = remote,
            Samples = samples,
            Timestamp = DateTime.Now
        };
    }

    private void ProcessAck(byte cmd, byte[] data, IPEndPoint remote)
    {
        // ACK 帧低频且关键：逐帧记入收发日志，便于现场确认设备是否回了响应及耗时
        RaiseLog($"RX[{remote}] 响应 CMD=0x{cmd:X2} {ToHex(data)}");
        byte index = data.Length > 0 ? data[0] : (byte)0;
        var ackData = data.Length > 1 ? data[1..] : [];
        AckReceived?.Invoke(this, new UdpAckFrame { Cmd = cmd, Index = index, Data = ackData, Remote = remote });

        // 唤醒等待该命令码的请求（F6：按命令码精确移除，不影响其它在途命令）
        if (_pendingAcks.TryRemove(cmd, out var tcs))
        {
            tcs.TrySetResult(data);
        }
    }

    #endregion

    #region 命令下发(写参数 / 控制命令)

    /// <summary>写参数(CMD 0x04)，等待 0x06 响应</summary>
    /// <param name="index">参数索引(0=上限,1=下限)</param>
    /// <param name="value">int32，按小端序写入(与文档下限示例一致：值100→64 00 00 00)</param>
    /// <param name="timeoutMs">等待响应超时(ms)</param>
    /// <returns>响应数据</returns>
    public async Task<byte[]> SendWriteParameterAsync(byte index, int value, int timeoutMs = 1000)
    {
        var data = new byte[5];
        data[0] = index;
        data[1] = (byte)(value & 0xFF);          // 小端序：最低字节在前
        data[2] = (byte)((value >> 8) & 0xFF);
        data[3] = (byte)((value >> 16) & 0xFF);
        data[4] = (byte)((value >> 24) & 0xFF);
        var frame = BuildFrame(UdpCommand.M2S_AskWritePar, data);
        return await SendAndWaitAckAsync(frame, UdpCommand.S2M_AckWritePar, timeoutMs).ConfigureAwait(false);
    }

    /// <summary>写参数(枚举重载)</summary>
    public Task<byte[]> SendWriteParameterAsync(UdpParameter param, int value, int timeoutMs = 1000)
        => SendWriteParameterAsync((byte)param, value, timeoutMs);

    /// <summary>写上限报警值</summary>
    public Task<byte[]> SendUpperLimitAsync(int value, int timeoutMs = 1000)
        => SendWriteParameterAsync(UdpParameter.UpperLimit, value, timeoutMs);

    /// <summary>写下限报警值</summary>
    public Task<byte[]> SendLowerLimitAsync(int value, int timeoutMs = 1000)
        => SendWriteParameterAsync(UdpParameter.LowerLimit, value, timeoutMs);

    /// <summary>控制命令(CMD 0x12)，等待 0x13 响应</summary>
    /// <param name="index">命令索引(0=重量清零,1=编码器清零)</param>
    /// <param name="data">命令数据(通常 0x01)</param>
    /// <param name="timeoutMs">等待响应超时(ms)</param>
    public async Task<byte[]> SendControlCommandAsync(byte index, byte data, int timeoutMs = 1000)
    {
        var d = new byte[] { index, data };
        var frame = BuildFrame(UdpCommand.M2S_AskDoCmd, d);
        return await SendAndWaitAckAsync(frame, UdpCommand.S2M_AckDoCmd, timeoutMs).ConfigureAwait(false);
    }

    /// <summary>控制命令(枚举重载)</summary>
    public Task<byte[]> SendControlCommandAsync(UdpControlIndex cmd, byte data = 0x01, int timeoutMs = 1000)
        => SendControlCommandAsync((byte)cmd, data, timeoutMs);

    /// <summary>重量清零</summary>
    public Task<byte[]> SendWeightZeroAsync(int timeoutMs = 1000)
        => SendControlCommandAsync(UdpControlIndex.WeightZero, 0x01, timeoutMs);

    /// <summary>编码器计数清零</summary>
    public Task<byte[]> SendEncoderZeroAsync(int timeoutMs = 1000)
        => SendControlCommandAsync(UdpControlIndex.EncoderCountZero, 0x01, timeoutMs);

    #endregion

    #region 原始收发

    /// <summary>发送原始十六进制帧到设备(不等待响应，调试用)</summary>
    public void SendRawHex(string hex)
    {
        var bytes = ParseHex(hex);
        SendRaw(bytes);
    }

    /// <summary>发送原始字节到设备(不等待响应，调试用；经共享 socket 下发)</summary>
    public void SendRaw(byte[] frame)
    {
        var sub = _subscription ?? throw new InvalidOperationException("UDP 未启动");
        var deviceEp = _deviceEp ?? throw new InvalidOperationException("未配置有效的设备端点（DeviceIp/DevicePort）");
        sub.SendTo(frame, deviceEp);
        RaiseLog($"TX[{deviceEp}] {ToHex(frame)}");
    }

    #endregion

    #region 帧构建/校验

    /// <summary>构建 UDP 协议帧</summary>
    /// <param name="cmd">命令码</param>
    /// <param name="data">数据字段</param>
    /// <returns>完整帧</returns>
    public static byte[] BuildFrame(byte cmd, byte[] data)
    {
        int len = 8 + (data?.Length ?? 0); // 3(头)+2(长)+1(cmd)+data+2(crc)
        var frame = new byte[len];
        frame[0] = UdpCommand.Header1;   // 0xAA
        frame[1] = UdpCommand.Header2;   // 0x55
        frame[2] = UdpCommand.BroadcastId; // 0xFF
        frame[3] = (byte)(len & 0xFF);     // 帧长低字节
        frame[4] = (byte)((len >> 8) & 0xFF); // 帧长高字节
        frame[5] = cmd;
        if (data != null && data.Length > 0)
        {
            Buffer.BlockCopy(data, 0, frame, 6, data.Length);
        }
        var crc = CalcCrc(frame, 0, len - 2);
        frame[len - 2] = (byte)(crc & 0xFF);      // CRC 低字节在前
        frame[len - 1] = (byte)((crc >> 8) & 0xFF);
        return frame;
    }

    /// <summary>校验帧：检查帧头/帧长/CRC，输出命令码与数据</summary>
    public static bool TryValidateFrame(byte[] frame, out byte cmd, out byte[] data)
    {
        cmd = 0;
        data = [];
        if (frame.Length < 8) return false;
        if (frame[0] != UdpCommand.Header1 || frame[1] != UdpCommand.Header2) return false;
        int len = frame[3] | (frame[4] << 8);
        if (len != frame.Length) return false;
        // CRC 校验
        var crc = CalcCrc(frame, 0, len - 2);
        var recvCrc = (ushort)(frame[len - 2] | (frame[len - 1] << 8));
        if (crc != recvCrc) return false;
        cmd = frame[5];
        data = new byte[len - 8];
        if (data.Length > 0)
        {
            Buffer.BlockCopy(frame, 6, data, 0, data.Length);
        }
        return true;
    }

    private async Task<byte[]> SendAndWaitAckAsync(byte[] frame, byte expectedAckCmd, int timeoutMs)
    {
        var sub = _subscription ?? throw new InvalidOperationException("UDP 未启动");
        var deviceEp = _deviceEp ?? throw new InvalidOperationException("未配置有效的设备端点（DeviceIp/DevicePort）");
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);

        // F6：同一 ACK 命令码已有请求在途则拒绝（协议无法区分同类型并发命令的响应）；
        // 不同命令码（写参数 0x06 / 控制 0x13 等）可并发在途，各自拿到自己的 ACK。
        if (!_pendingAcks.TryAdd(expectedAckCmd, tcs))
        {
            throw new InvalidOperationException($"已有等待 0x{expectedAckCmd:X2} 响应的命令在途，请待其完成后再发同类命令");
        }

        try
        {
            sub.SendTo(frame, deviceEp);
            RaiseLog($"TX[{deviceEp}] {ToHex(frame)}");

            return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // F6：累计超时次数指标写入设备日志（便于发现链路/响应劣化趋势）
            int timeouts = Interlocked.Increment(ref _ackTimeoutCount);
            AppendLog(HardwareLogLevel.Warn, $"等待 0x{expectedAckCmd:X2} 响应超时（累计第 {timeouts} 次）");
            throw new TimeoutException(string.Format(LanguageManager.Instance["EXC_WaitRespTimeout"], expectedAckCmd));
        }
        finally
        {
            // F6：只移除自己的键并校验引用相等——若已被接收处理器取出或已被取消则不动它
            if (_pendingAcks.TryGetValue(expectedAckCmd, out var current) && ReferenceEquals(current, tcs))
            {
                _pendingAcks.TryRemove(expectedAckCmd, out _);
            }
        }
    }

    /// <summary>CRC-16/MODBUS：多项式 0x8005(反射 0xA001)，初值 0xFFFF，输入输出反转</summary>
    private static ushort CalcCrc(byte[] data, int offset, int length)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < length; i++)
        {
            crc ^= data[offset + i];
            for (int j = 0; j < 8; j++)
            {
                if ((crc & 0x0001) != 0)
                    crc = (ushort)((crc >> 1) ^ 0xA001);
                else
                    crc = (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    /// <summary>解析 24 位有符号整数(小端序：b0 为最低字节)。
    /// 与文档示例一致：字节 CF FE FF → 值 0xFFFECF = -305；
    /// 字节 01 00 00 → 值 1。</summary>
    private static int ParseInt24(byte b0, byte b1, byte b2)
    {
        int v = (b2 << 16) | (b1 << 8) | b0;
        if ((v & 0x800000) != 0) v -= 0x1000000;
        return v;
    }

    /// <summary>字节转十六进制字符串(空格分隔大写)</summary>
    public static string ToHex(byte[] data)
    {
        if (data.Length == 0) return string.Empty;
        var sb = new StringBuilder(data.Length * 3);
        for (int i = 0; i < data.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[i].ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary>十六进制字符串(空格分隔)转字节</summary>
    public static byte[] ParseHex(string hex)
    {
        hex = hex.Replace(" ", "").Replace(",", "").Replace("\r", "").Replace("\n", "");
        if (hex.Length % 2 != 0)
            throw new FormatException(LanguageManager.Instance["EXC_HexLengthOdd"]);
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }

    private void RaiseLog(string msg) => Log?.Invoke(this, msg);

    /// <summary>运行期错误写入内存日志缓冲（节流：持续异常时最多每秒一条，避免刷爆环形缓冲）</summary>
    private void AppendRuntimeErrorThrottled(string message)
    {
        DateTime now = DateTime.Now;
        if ((now - _lastRuntimeErrorLogAt).TotalSeconds < 1)
        {
            return;
        }
        _lastRuntimeErrorLogAt = now;
        AppendLog(HardwareLogLevel.Warn, message);
    }

    #endregion
}
