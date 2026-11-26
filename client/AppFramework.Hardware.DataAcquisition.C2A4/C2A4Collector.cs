// ============================================================================
//  文件：C2A4Collector.cs
//  说明：C2A4 采集卡采集器（DataCollectorBase<C2A4DataFrame>）。一张物理卡 = 本实例 =
//        6 通道（Analog0..3 / Encoder0..1）+ 从站号 + 卡采样率。
//        连接 = 经 ICollectorBusCoordinator 统一完成进程级总线初始化与各卡定时器启动
//        （跨卡必须一起启动，采集器不再自行触发全局初始化）；就绪后向总线管理器取
//        本实例的「实际从站号」（配置值只决定总线顺序，1..N 由协调器统一编址，避免
//        多卡配置重复时全部抢读 1 号卡），随后在探测窗口内成功一次 FIFO 批量读即判连接；
//        采集循环按该实际从站号走 FIFO 批量读取 6 通道，卡侧满量程直出换算后每批产出
//        多采样点帧 PublishAsync（经管道→换算层→事件总线）。
//        连接/断开由 HardwareDeviceBase 模板驱动；EtherCAT 原生调用统一经管理器串行化。
//        无硬件/总线未就绪时降级为连接失败，不抛异常。
// ============================================================================

using System.Diagnostics;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Manager;
using AppFramework.Hardware.DataAcquisition.C2A4.Models;
using AppFramework.Hardware.DataAcquisition.C2A4.Plugins;
using AppFramework.Hardware.DataAcquisition.Models;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Hardware.DataAcquisition.C2A4;

/// <summary>
/// C2A4 采集卡采集器：连接经协调器附着已就绪总线，后台线程按 FIFO 批量读取产出实时帧。
/// </summary>
public sealed class C2A4Collector : DataCollectorBase<C2A4DataFrame>
{
    /// <summary>单通道批量缓冲上限（对齐老程序 a0[20000] 预分配）</summary>
    private const int BatchBufferLength = 20000;

    private readonly C2A4Options _options;
    private readonly C2A4BusManager _bus = C2A4BusManager.Instance;
    private readonly ICollectorBusCoordinator _coordinator;

    /// <summary>设备级通讯地址（通道寻址范式：slave:channel 序列化串；构造期建好，6 通道；连接成功后按实际从站号重建）</summary>
    private IHardwareAddressProvider _commAddresses;

    /// <summary>本实例在总线上的实际从站号（协调器统一编址后确定；未连接时等于配置值，仅供地址展示）</summary>
    private int _slaveNo;

    // 每卡 6 通道预分配批量缓冲（字段级，避免每帧分配）；列序 Analog0..3 / Encoder0..1
    private readonly int[] _bufAnalog0 = new int[BatchBufferLength];
    private readonly int[] _bufAnalog1 = new int[BatchBufferLength];
    private readonly int[] _bufAnalog2 = new int[BatchBufferLength];
    private readonly int[] _bufAnalog3 = new int[BatchBufferLength];
    private readonly int[] _bufEncoder0 = new int[BatchBufferLength];
    private readonly int[] _bufEncoder1 = new int[BatchBufferLength];

    private CancellationTokenSource? _cts;
    private Task? _pollLoop;

    // 最新一帧原始直出快照（供功能页读取未换算值；与发布解耦）
    private readonly object _rawLock = new();
    private C2A4Sample _latestRaw;
    private bool _hasRaw;

    /// <param name="options">采集卡实例配置</param>
    /// <param name="coordinator">跨卡总线协调器（统一初始化/启动/重启；连接前须就绪）</param>
    public C2A4Collector(C2A4Options options, ICollectorBusCoordinator coordinator)
        : base((options ?? throw new ArgumentNullException(nameof(options))).Name,
               HardwareDeviceTypes.C2A4,
               C2A4CollectorPlugin.Instance.DisplayNameKey)
    {
        _options = options;
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _slaveNo = options.SlaveId;
        _commAddresses = new HardwareAddressProvider(BuildAddressPoints(_slaveNo));
    }

    /// <summary>
    /// 非 Modbus 硬件的地址落地范式：EtherCAT 从站无寄存器概念，
    /// 物理地址为 slave:channel 序列化串（<see cref="AddressKind.Channel"/>）；
    /// 本设备为被动轮询判活（DataFreshness），不声明固定心跳读/写槽，心跳路径行为不变。
    /// </summary>
    public override IHardwareAddressProvider? CommAddresses => _commAddresses;

    /// <summary>轮询型采集：按最近有效帧接收时间判数据新鲜度（无数据即判离线）</summary>
    public override HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.DataFreshness;

    /// <summary>
    /// 连接核心：经协调器统一确保总线就绪（幂等，跨卡一起初始化/启动）后，须在探测窗口内
    /// 成功一次 FIFO 批量读（原生调用返回成功）才判连接。无硬件/总线未就绪 → 返回 false（降级）。
    /// </summary>
    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        StopCore();

        // 跨卡统一初始化/启动（幂等）；采集器不再自行触发全局 Mb_InitEcat
        if (!_coordinator.EnsureBusReady())
        {
            AppendLog(HardwareLogLevel.Warn, "C2A4 总线未就绪（未枚举到采集卡或无可用网口）");
            return false;
        }

        // 取协调器分配的实际从站号：配置值只决定拼接/启动顺序，多卡配置重复时不能拿配置值直接读，
        // 否则所有采集器都会读到同一个从站（历史故障：N 张卡全部显示 1 号卡数据）。
        if (!_bus.TryGetSlaveNo(Name, out int slaveNo))
        {
            AppendLog(HardwareLogLevel.Warn, "C2A4 卡未在总线编址中登记（协调器未分配从站号），连接中止");
            return false;
        }

        if (slaveNo != _slaveNo)
        {
            _slaveNo = slaveNo;
            _commAddresses = new HardwareAddressProvider(BuildAddressPoints(slaveNo));
        }

        if (slaveNo != _options.SlaveId)
        {
            AppendLog(HardwareLogLevel.Info, $"C2A4 总线分配实际从站号 {slaveNo}（配置值 {_options.SlaveId}）");
        }

        // 首个批量读探测：窗口内原生批量调用成功即认为链路可用（总线在应答）。
        // 低频卡首批可能尚未达批量阈值，此时 TryReadBatch 返回 true 且 sampleCount=0，
        // 视为连接建立（心跳判活随后按数据新鲜度兜底）。
        Stopwatch sw = Stopwatch.StartNew();
        bool probed = false;
        while (sw.ElapsedMilliseconds < _options.ConnectProbeTimeoutMs && !probed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_bus.TryReadBatch(_slaveNo, _options.SampleRateHz,
                    _bufAnalog0, _bufAnalog1, _bufAnalog2, _bufAnalog3, _bufEncoder0, _bufEncoder1,
                    out _, out _))
            {
                probed = true;
            }
            else
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }

        if (!probed)
        {
            AppendLog(HardwareLogLevel.Warn, "C2A4 连接探测超时：总线未响应批量读取");
            return false;
        }

        _cts = new CancellationTokenSource();
        _pollLoop = Task.Run(() => PollLoopAsync(_cts.Token));
        return true;
    }

    /// <summary>断开核心：停止轮询线程（定时器由协调器统一管理，此处不逐卡停）。</summary>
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

    /// <summary>读取最新一帧原始值快照（未换算；6 通道；尚无数据返回 null）。</summary>
    /// <returns>原始通道直出快照</returns>
    public RawChannelSnapshot? ReadRawSnapshot()
    {
        lock (_rawLock)
        {
            if (!_hasRaw)
            {
                return null;
            }

            // 阶段 2 B2：取消一次 int[6] 中转（本方法被 12.5Hz DispatcherTimer 调用，量级小，但字段直取更干净）。
            C2A4Sample latest = _latestRaw;
            string[] channelIds = C2A4Channels.All;
            var values = new RawChannelValue[channelIds.Length];
            values[0] = new RawChannelValue(channelIds[0], latest.RawA0);
            values[1] = new RawChannelValue(channelIds[1], latest.RawA1);
            values[2] = new RawChannelValue(channelIds[2], latest.RawA2);
            values[3] = new RawChannelValue(channelIds[3], latest.RawA3);
            values[4] = new RawChannelValue(channelIds[4], latest.RawE0);
            values[5] = new RawChannelValue(channelIds[5], latest.RawE1);

            return new RawChannelSnapshot(
                Name,
                values,
                DateTimeOffset.Now,
                _options.SampleRateHz > 0 ? _options.SampleRateHz : null);
        }
    }

    /// <summary>
    /// 请求编码器硬件清零（写 0）。仅编码器通道（Encoder0/Encoder1）支持，
    /// 模拟量通道返回 false（框架回退软件清零）。
    /// </summary>
    /// <param name="channelId">通道 Id</param>
    /// <returns>执行成功返回 true</returns>
    public bool TryEncoderZero(string channelId)
    {
        int index = C2A4Channels.IndexOf(channelId);
        // Encoder0/1 对应 6 值索引 4/5 → 原生编码器通道号 0/1
        if (index < C2A4Channels.AnalogCount)
        {
            return false;
        }

        int encoderChannel = index - C2A4Channels.AnalogCount;
        return _bus.TrySetEncoder(_slaveNo, encoderChannel, 0);
    }

    /// <summary>采集循环：按 FIFO 水位批量读取 6 通道，换算后每批发布整帧（多采样点）。</summary>
    private async Task PollLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            int delayMs;
            try
            {
                if (!_bus.TryReadBatch(_slaveNo, _options.SampleRateHz,
                        _bufAnalog0, _bufAnalog1, _bufAnalog2, _bufAnalog3, _bufEncoder0, _bufEncoder1,
                        out int sampleCount, out int fifoCount))
                {
                    // 总线掉线：运行期错误上报，交由心跳/重连处理
                    SetState(HardwareConnectionState.Error);
                    AppendLog(HardwareLogLevel.Error, "C2A4 批量读取失败，总线可能已断开");
                    break;
                }

                if (fifoCount >= C2A4BusManager.FifoWarnThreshold)
                {
                    AppendLog(HardwareLogLevel.Warn, $"C2A4 FIFO 水位偏高（{fifoCount}），接近溢出");
                }

                if (sampleCount <= 0)
                {
                    // 未达批量阈值：按老程序节奏短暂等待（有缓存数据读更快）
                    delayMs = fifoCount > 0 ? 1 : 5;
                }
                else
                {
                    // 阶段 4 D1a：异步等待发布，不再同步阻塞采集线程
                    await EmitBatchAsync(sampleCount, token).ConfigureAwait(false);
                    delayMs = 1;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppendLog(HardwareLogLevel.Error, $"C2A4 采集循环异常：{ex.Message}");
                delayMs = 100;
            }

            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>阶段 2 B4：大帧切换 AllocateUninitializedArray 的阈值（C2A4Sample 72 字节 × 1000 = 70KB）。</summary>
    private const int LohUninitializedThreshold = 1000;

    /// <summary>
    /// 把本次批量读回的 6 通道原始缓冲转为物理值采样并发布整帧。
    /// 阶段 4 D1a：改 async——发布链路（管道→总线有界通道）在通道满时走背压等待，
    /// 旧的 <c>GetAwaiter().GetResult()</c> 会把“异步让出”变成“占住采集线程”，与 2000Hz 批量节奏抢线程；
    /// 同时分列传 <paramref name="token"/>（原为 CancellationToken.None），停采时不再卡在写通道上。</summary>
    private async Task EmitBatchAsync(int sampleCount, CancellationToken token)
    {
        DateTime now = DateTime.Now;
        // 阶段 2（性能优化 B4）：大帧走 GC.AllocateUninitializedArray。C2A4Sample = 72 字节，1000 项约 70KB（逼近但尚未进 LOH），
        // 2000 项（~140KB）起确定进 LOH。LOH 新分配会触发 zero-init memset，我们接下来又会把每个 index 写满——
        // 跳过 zero-init 直接省掉这一轮 memset（对大帧可观测）。小帧仍走 new[]（避免 AllocateUninitializedArray 小尺寸时的额外开销）。
        // 前提：下面循环必须完整写入 struct 每一字段——B2 已将 C2A4Sample 改 12 值字段内联，循环里正好逐字段写满，无残留。
        C2A4Sample[] samples = sampleCount >= LohUninitializedThreshold
            ? GC.AllocateUninitializedArray<C2A4Sample>(sampleCount)
            : new C2A4Sample[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            int ra0 = _bufAnalog0[i];
            int ra1 = _bufAnalog1[i];
            int ra2 = _bufAnalog2[i];
            int ra3 = _bufAnalog3[i];
            int re0 = _bufEncoder0[i];
            int re1 = _bufEncoder1[i];

            // 阶段 2（性能优化 B2）：取消内层 new double[6] + new int[6]。struct 内联 12 个值字段，
            // 每采样点 2 次数组分配 → 0 次；大帧内存仅取决于 C2A4Sample[] 本身（ B4 可进一步换 AllocateUninitializedArray）。
            samples[i] = new C2A4Sample
            {
                A0 = C2A4Options.ToAnalogPhysical((short)ra0),
                A1 = C2A4Options.ToAnalogPhysical((short)ra1),
                A2 = C2A4Options.ToAnalogPhysical((short)ra2),
                A3 = C2A4Options.ToAnalogPhysical((short)ra3),
                E0 = C2A4Options.ToEncoderPhysical(re0),
                E1 = C2A4Options.ToEncoderPhysical(re1),
                RawA0 = ra0,
                RawA1 = ra1,
                RawA2 = ra2,
                RawA3 = ra3,
                RawE0 = re0,
                RawE1 = re1,
            };
        }

        lock (_rawLock)
        {
            _latestRaw = samples[sampleCount - 1];
            _hasRaw = true;
        }

        var record = new DataCollectorRecord<C2A4DataFrame>
        {
            Source = Name,
            Timestamp = new DateTimeOffset(now.ToUniversalTime()).ToUnixTimeMilliseconds(),
            Data = new C2A4DataFrame
            {
                SlaveNo = _slaveNo,
                Samples = samples,
                Timestamp = now,
                SampleRateHz = _options.SampleRateHz
            }
        };

        await PublishAsync(record, token).ConfigureAwait(false);
        TouchDataReceived();
    }

    /// <summary>停止采集循环（幂等）。定时器停止归协调器统一管理，本方法不逐卡停表。</summary>
    private void StopCore()
    {
        CancellationTokenSource? cts = _cts;
        _cts = null;
        if (cts is not null)
        {
            cts.Cancel();
            try
            {
                _pollLoop?.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // 忽略等待异常，确保后续释放
            }
            cts.Dispose();
            _pollLoop = null;
        }
    }

    /// <summary>构造 6 通道通讯地址点（slave:channelIndex；模拟量读写槽位区分编码器）。</summary>
    private static IReadOnlyList<HardwareAddressPoint> BuildAddressPoints(int slaveId)
    {
        var points = new List<HardwareAddressPoint>(C2A4Sample.ChannelCount);
        for (int i = 0; i < C2A4Channels.AnalogCount; i++)
        {
            points.Add(new HardwareAddressPoint($"Analog{i}", $"{slaveId}:{i}",
                AddressAccess.Read, AddressKind.Channel, "ADDR_AnalogChannel"));
        }
        for (int i = 0; i < C2A4Channels.EncoderCount; i++)
        {
            points.Add(new HardwareAddressPoint($"Encoder{i}", $"{slaveId}:{i}",
                AddressAccess.ReadWrite, AddressKind.Channel, "ADDR_EncoderChannel"));
        }
        return points;
    }
}
