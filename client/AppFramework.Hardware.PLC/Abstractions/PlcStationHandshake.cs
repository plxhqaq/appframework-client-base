using System.Runtime.CompilerServices;
using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Hardware.PLC.Abstractions;

/// <summary>工站信号映射（字/位两种预设，可逐信号改地址与位号）。</summary>
public sealed class PlcStationSignalMap
{
    public PlcSignalAddress Trigger { get; set; } = new(PlcSignalMode.WordBit, "DM1", 0);
    public PlcSignalAddress Reset { get; set; } = new(PlcSignalMode.WordBit, "DM1", 1);
    public PlcSignalAddress ValidationFail { get; set; } = new(PlcSignalMode.WordBit, "DM14", 0);
    public PlcSignalAddress ResultOk { get; set; } = new(PlcSignalMode.WordBit, "DM13", 0);
    public PlcSignalAddress ResultNg { get; set; } = new(PlcSignalMode.WordBit, "DM13", 1);
    public PlcSignalAddress Completion { get; set; } = new(PlcSignalMode.WordBit, "DM10", 0);
    public string BarcodeAddress { get; set; } = "DM20";
    public int BarcodeLength { get; set; } = 19;
    public string BarcodeEncoding { get; set; } = "ASCII";
    public bool TimestampFallbackWhenBarcodeEmpty { get; set; } = true;
    public string HeartbeatReadAddress { get; set; } = string.Empty;
    public string HeartbeatWriteAddress { get; set; } = string.Empty;
    public int HeartbeatPeriodMs { get; set; } = 1000;
    public int HeartbeatTimeoutMs { get; set; } = 3000;

    /// <summary>旧地址偏移位映射预设：+1 触发/复位位、+10 完成位、+13 结果 OK/NG 位、+14 校验失败位、+20 条码（注意区别于模块运行态的整字 Ack/Result 协议）。</summary>
    public static PlcStationSignalMap LegacyWordPreset(int addressStart, string? plcTypeId = null)
    {
        return new PlcStationSignalMap
        {
            Trigger = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.WordBit, addressStart, 1, 0),
            Reset = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.WordBit, addressStart, 1, 1),
            ValidationFail = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.WordBit, addressStart, 14, 0),
            ResultOk = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.WordBit, addressStart, 13, 0),
            ResultNg = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.WordBit, addressStart, 13, 1),
            Completion = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.WordBit, addressStart, 10, 0),
            BarcodeAddress = PlcAddressFormat.Word(plcTypeId, addressStart, 20),
            BarcodeLength = 19,
            BarcodeEncoding = "ASCII",
            TimestampFallbackWhenBarcodeEmpty = true
        };
    }

    /// <summary>独立位信号预设：触发/复位/校验失败/结果 OK/NG/完成各占一个独立位地址。</summary>
    public static PlcStationSignalMap BitPreset(int addressStart, string? plcTypeId = null)
    {
        return new PlcStationSignalMap
        {
            Trigger = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.StandaloneBit, addressStart, 0),
            Reset = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.StandaloneBit, addressStart, 1),
            ValidationFail = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.StandaloneBit, addressStart, 2),
            ResultOk = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.StandaloneBit, addressStart, 3),
            ResultNg = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.StandaloneBit, addressStart, 4),
            Completion = PlcAddressFormat.Signal(plcTypeId, PlcSignalMode.StandaloneBit, addressStart, 5),
            BarcodeAddress = PlcAddressFormat.Word(plcTypeId, addressStart, 20),
            BarcodeLength = 19,
            BarcodeEncoding = "ASCII",
            TimestampFallbackWhenBarcodeEmpty = true
        };
    }

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        Check(Trigger, nameof(Trigger));
        Check(Reset, nameof(Reset));
        Check(ValidationFail, nameof(ValidationFail));
        Check(ResultOk, nameof(ResultOk));
        Check(ResultNg, nameof(ResultNg));
        Check(Completion, nameof(Completion));
        if (string.Equals(ResultOk.Address, ResultNg.Address, StringComparison.OrdinalIgnoreCase)
            && ResultOk.BitIndex == ResultNg.BitIndex
            && ResultOk.Mode == ResultNg.Mode)
        {
            errors.Add("结果 OK 与 NG 信号不能指向同一位");
        }
        if (string.Equals(ResultOk.Address, Completion.Address, StringComparison.OrdinalIgnoreCase)
            && ResultOk.BitIndex == Completion.BitIndex
            && ResultOk.Mode == Completion.Mode)
        {
            errors.Add("结果 OK 与完成信号不能指向同一位");
        }
        if (string.IsNullOrWhiteSpace(BarcodeAddress)) errors.Add("条码区地址不能为空");
        if (BarcodeLength is < 1 or > 64) errors.Add("条码长度必须在 1–64 之间");
        if (string.IsNullOrWhiteSpace(BarcodeEncoding)) errors.Add("条码编码不能为空");
        if (HeartbeatPeriodMs is < 100 or > 60000) errors.Add("内部心跳周期必须在 100–60000ms 之间");
        if (HeartbeatTimeoutMs is < 100 or > 120000) errors.Add("内部心跳超时必须在 100–120000ms 之间");
        if (HeartbeatTimeoutMs < HeartbeatPeriodMs) errors.Add("内部心跳超时必须不小于心跳周期");
        return errors;

        void Check(PlcSignalAddress signal, string name)
        {
            if (!signal.IsValid()) errors.Add($"{name} 信号地址无效（字内位位号须为 0–15）");
        }
    }
}

/// <summary>跨品牌 PLC 信号读写：统一处理整字、独立位、字内位（读改写）与同字多信号原子写入。</summary>
public static class PlcSignalIo
{
    private static readonly ConditionalWeakTable<IPlcClient, SemaphoreSlim> Gates = new();

    public static async Task<bool> ReadAsync(IPlcClient plc, PlcSignalAddress signal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plc);
        if (!signal.IsValid()) throw new ArgumentException("PLC 信号地址无效", nameof(signal));
        switch (signal.Mode)
        {
            case PlcSignalMode.Word:
                return await plc.ReadAsync<ushort>(signal.Address, cancellationToken).ConfigureAwait(false) != 0;
            case PlcSignalMode.StandaloneBit:
            {
                bool[] bits = await plc.ReadBitsAsync(signal.Address, 1, cancellationToken).ConfigureAwait(false);
                return bits.Length > 0 && bits[0];
            }
            case PlcSignalMode.WordBit:
            {
                ushort word = await plc.ReadAsync<ushort>(signal.Address, cancellationToken).ConfigureAwait(false);
                return PlcBitOperations.GetBit(word, signal.BitIndex);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(signal));
        }
    }

    public static Task WriteAsync(IPlcClient plc, PlcSignalAddress signal, bool value, CancellationToken cancellationToken = default)
        => WriteManyAsync(plc, [(signal, value)], cancellationToken);

    /// <summary>
    /// 原子写入多个信号：同一字内的多个字内位合并为一次读改写一次写入，
    /// 位模式下可将「结果 OK/NG + 完成」同时落盘，避免 PLC 先看到完成却读不到结果的时序竞态。
    /// </summary>
    public static async Task WriteManyAsync(IPlcClient plc,
        IReadOnlyList<(PlcSignalAddress Signal, bool Value)> writes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plc);
        ArgumentNullException.ThrowIfNull(writes);
        foreach ((PlcSignalAddress signal, _) in writes)
        {
            if (!signal.IsValid()) throw new ArgumentException("PLC 信号地址无效", nameof(writes));
        }

        SemaphoreSlim gate = Gates.GetValue(plc, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 独立位直接写
            foreach ((PlcSignalAddress signal, bool value) in writes.Where(w => w.Signal.Mode == PlcSignalMode.StandaloneBit))
            {
                await plc.WriteBitAsync(signal.Address, value, cancellationToken).ConfigureAwait(false);
            }

            // 整字信号直接写 1/0
            foreach ((PlcSignalAddress signal, bool value) in writes.Where(w => w.Signal.Mode == PlcSignalMode.Word))
            {
                await plc.WriteAsync(signal.Address, (ushort)(value ? 1 : 0), cancellationToken).ConfigureAwait(false);
            }

            // 字内位按地址分组，每组一次读改写一次写
            foreach (IGrouping<string, (PlcSignalAddress Signal, bool Value)> group in writes
                .Where(w => w.Signal.Mode == PlcSignalMode.WordBit)
                .GroupBy(w => w.Signal.Address, StringComparer.OrdinalIgnoreCase))
            {
                ushort word = await plc.ReadAsync<ushort>(group.Key, cancellationToken).ConfigureAwait(false);
                foreach ((PlcSignalAddress signal, bool value) in group)
                {
                    word = value
                        ? PlcBitOperations.SetBit(word, signal.BitIndex)
                        : PlcBitOperations.ClearBit(word, signal.BitIndex);
                }
                await plc.WriteAsync(group.Key, word, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>统一工站握手驱动：触发上升沿、校验失败位、结果+完成写入、内部心跳与复位清理。</summary>
public sealed class PlcStationHandshakeDriver
{
    private readonly RisingEdgeDetector _triggerEdge = new();
    private readonly PlcHeartbeatMonitor _heartbeat;

    public PlcStationHandshakeDriver(PlcStationSignalMap map)
    {
        Map = map ?? throw new ArgumentNullException(nameof(map));
        _heartbeat = new PlcHeartbeatMonitor(
            TimeSpan.FromMilliseconds(Math.Max(100, map.HeartbeatPeriodMs)),
            TimeSpan.FromMilliseconds(Math.Max(100, map.HeartbeatTimeoutMs)));
    }

    public PlcStationSignalMap Map { get; }
    public PlcHeartbeatMonitor Heartbeat => _heartbeat;
    public RisingEdgeDetector TriggerEdge => _triggerEdge;

    public async Task<bool> PollTriggerRisingAsync(IPlcClient plc, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        bool trigger = await PlcSignalIo.ReadAsync(plc, Map.Trigger, cancellationToken).ConfigureAwait(false);
        bool rising = _triggerEdge.Update(trigger);
        if (string.IsNullOrWhiteSpace(Map.HeartbeatReadAddress) && string.IsNullOrWhiteSpace(Map.HeartbeatWriteAddress))
        {
            return rising;
        }

        if (!string.IsNullOrWhiteSpace(Map.HeartbeatWriteAddress) && _heartbeat.IsWriteDue(nowUtc))
        {
            await plc.WriteAsync(Map.HeartbeatWriteAddress, (ushort)1, cancellationToken).ConfigureAwait(false);
            _heartbeat.MarkWritten(nowUtc);
        }
        bool alive = trigger;
        if (!string.IsNullOrWhiteSpace(Map.HeartbeatReadAddress))
        {
            alive = await plc.ReadAsync<ushort>(Map.HeartbeatReadAddress, cancellationToken).ConfigureAwait(false) != 0;
        }
        if (alive) _heartbeat.MarkAcknowledged(nowUtc);
        else _heartbeat.EvaluateTimeout(nowUtc);
        return rising;
    }

    /// <summary>校验失败：写结果 NG + 校验失败位 0→1（同时写完成信号/读回由 PLC 复位清理）。</summary>
    public Task WriteValidationFailureAsync(IPlcClient plc, CancellationToken cancellationToken = default)
        => PlcSignalIo.WriteManyAsync(plc,
        [
            (Map.ResultOk, false),
            (Map.ResultNg, true),
            (Map.ValidationFail, true),
            (Map.Completion, true)
        ], cancellationToken);

    /// <summary>正常测试完成：先写结果 OK/NG，再写完成信号上升沿；位模式下同一次字写入完成。</summary>
    public Task WriteResultAsync(IPlcClient plc, bool isOk, CancellationToken cancellationToken = default)
        => PlcSignalIo.WriteManyAsync(plc,
        [
            (Map.ResultOk, isOk),
            (Map.ResultNg, !isOk),
            (Map.ValidationFail, false),
            (Map.Completion, true)
        ], cancellationToken);

    /// <summary>PLC 复位后清结果/校验失败/完成信号并重建触发上升沿基线。</summary>
    public async Task ClearAsync(IPlcClient plc, CancellationToken cancellationToken = default)
    {
        await PlcSignalIo.WriteManyAsync(plc,
        [
            (Map.ResultOk, false),
            (Map.ResultNg, false),
            (Map.ValidationFail, false),
            (Map.Completion, false)
        ], cancellationToken).ConfigureAwait(false);
        _triggerEdge.Reset();
    }
}
