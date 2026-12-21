using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>一次握手读数快照（启动/收结果完成请求来自同一字的 bit0/bit1；应答字收触发完成/测试完成两位独立）。</summary>
public readonly record struct InternalResistancePlcSnapshot(
    bool StartRequest,
    bool ResetRequest,
    bool TriggerReply,
    bool TestComplete)
{
    public ushort AckWord => (ushort)(
        (TestComplete ? InternalResistanceAddressTable.AckResultReady : 0)
        | (TriggerReply ? InternalResistanceAddressTable.AckTesting : 0));
    public bool IsValidAck => true;
    public bool IsBusy => TriggerReply;
    public bool IsResultReady => TestComplete;
}

/// <summary>子站握手协议读写（地址来自 PLC 工位号点位表映射）。</summary>
public sealed class InternalResistancePlcHandshake
{
    private readonly IPlcWordAccess _plc;
    private readonly InternalResistancePlcStationConfig _config;

    public InternalResistancePlcHandshake(IPlcWordAccess plc, InternalResistancePlcStationConfig config)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public static InternalResistancePlcHandshake CreateForStation(IPlcWordAccess plc, int plcStationNumber) =>
        new(plc, InternalResistancePlcStationMap.Resolve(plcStationNumber));

    public InternalResistancePlcStationConfig Config => _config;

    public string StartRequestAddress => _plc.Word(_config.RequestWord, 0);
    public string AckWordAddress => _plc.Word(_config.AckWord, 0);
    public string ResultWordAddress => _plc.Word(_config.ResultWord, 0);
    public string BarcodeAddress => _plc.Word(_config.BarcodeWord, 0);

    public async Task<InternalResistancePlcSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        ushort request = await _plc.ReadWordAsync(StartRequestAddress, cancellationToken).ConfigureAwait(false);
        ushort ack = await _plc.ReadWordAsync(AckWordAddress, cancellationToken).ConfigureAwait(false);
        bool testComplete = PlcBitOperations.GetBit(ack, _config.TestComplete.Bit);
        bool triggerReply = PlcBitOperations.GetBit(ack, _config.TriggerReply.Bit);

        return new InternalResistancePlcSnapshot(
            StartRequest: PlcBitOperations.GetBit(request, _config.Trigger.Bit),
            ResetRequest: PlcBitOperations.GetBit(request, _config.ResultReceived.Bit),
            TriggerReply: triggerReply,
            TestComplete: testComplete);
    }

    public Task WriteAckAsync(ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteBitsAsync(AckWordAddress,
        [
            (_config.TestComplete.Bit, (value & InternalResistanceAddressTable.AckResultReady) != 0),
            (_config.TriggerReply.Bit, (value & InternalResistanceAddressTable.AckTesting) != 0)
        ], cancellationToken);

    /// <summary>只写收触发完成位（PLC 触发信号 1/0 握手应答），不影响测试完成位。</summary>
    public Task WriteTriggerReplyAsync(bool value, CancellationToken cancellationToken = default)
        => _plc.WriteBitsAsync(AckWordAddress, [(_config.TriggerReply.Bit, value)], cancellationToken);

    /// <summary>只写测试完成位（结果就绪），不影响收触发完成位。</summary>
    public Task WriteTestCompleteAsync(bool value, CancellationToken cancellationToken = default)
        => _plc.WriteBitsAsync(AckWordAddress, [(_config.TestComplete.Bit, value)], cancellationToken);

    public Task WriteResultAsync(ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteBitsAsync(ResultWordAddress,
        [
            (_config.ResultOk.Bit, (value & InternalResistanceAddressTable.ResultOk) != 0),
            (_config.ResultNg.Bit, (value & InternalResistanceAddressTable.ResultNg) != 0)
        ], cancellationToken);

    /// <summary>点位表无独立校验失败位，校验失败以结果 NG 位回写。</summary>
    public Task WriteValidationFailAsync(CancellationToken cancellationToken = default)
        => WriteResultAsync(InternalResistanceAddressTable.ResultNg, cancellationToken);

    public Task ClearValidationFailAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public async Task<string> ReadBarcodeAsync(
        int length = InternalResistanceAddressTable.BarcodeCharCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, InternalResistanceAddressTable.BarcodeCharCount);
        string raw = await _plc.ReadStringAsync(BarcodeAddress, length, cancellationToken).ConfigureAwait(false);
        return new string(raw.Take(length).Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray());
    }
}
