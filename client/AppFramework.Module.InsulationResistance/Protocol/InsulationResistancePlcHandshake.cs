using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Protocol;

/// <summary>
/// 电子测试点位表地址表：按 PLC 工位号取显式字地址，字内位号对应点位表的 .0/.1；
/// 地址串按 PLC 类型生成（基恩士 <c>DM{字}</c>，Modbus 纯数字）。
/// </summary>
public static class InsulationResistanceAddressTable
{
    public const int BarcodeCharCount = 24;
    public const ushort AckIdle = 0;
    public const ushort AckTesting = 2;
    public const ushort AckResultReady = 1;
    public const ushort ResultOk = 1;
    public const ushort ResultNg = 2;

    /// <summary>按 PLC 类型生成地址串（基恩士 DM / Modbus 纯数字）。</summary>
    public static string Word(string? plcTypeId, int word) => PlcAddressFormat.Word(plcTypeId, word, 0);

    public static IReadOnlyList<InsulationResistanceAddressEntry> ForStation(
        int plcStationNumber, string? plcTypeId = null) =>
        ForConfig(InsulationResistancePlcStationMap.Resolve(plcStationNumber), plcTypeId);

    public static IReadOnlyList<InsulationResistanceAddressEntry> ForConfig(
        InsulationResistancePlcStationConfig config, string? plcTypeId = null) =>
    [
        Bit("Trigger", "RT_Addr_Trigger", config.Trigger, plcTypeId),
        Bit("ResultReceived", "RT_Addr_ResultReceived", config.ResultReceived, plcTypeId),
        new("Barcode", "RT_Addr_Barcode", Word(plcTypeId, config.BarcodeWord), "string24"),
        Bit("TestComplete", "RT_Addr_TestComplete", config.TestComplete, plcTypeId),
        Bit("TriggerReply", "RT_Addr_TriggerReply", config.TriggerReply, plcTypeId),
        Bit("ResultOk", "RT_Addr_ResultOk", config.ResultOk, plcTypeId),
        Bit("ResultNg", "RT_Addr_ResultNg", config.ResultNg, plcTypeId)
    ];

    private static InsulationResistanceAddressEntry Bit(
        string key, string descriptionKey, InsulationResistancePlcSignalAddress signal, string? plcTypeId) =>
        new(key, descriptionKey, Word(plcTypeId, signal.Word), "bit", signal.Bit);
}

public sealed record InsulationResistanceAddressEntry(
    string Key,
    string DescriptionKey,
    string Address,
    string DataType,
    int? BitIndex = null);

public readonly record struct InsulationResistancePlcSnapshot(
    bool StartRequest,
    bool ResetRequest,
    bool TriggerReply,
    bool TestComplete)
{
    public ushort AckWord => (ushort)(
        (TestComplete ? InsulationResistanceAddressTable.AckResultReady : 0)
        | (TriggerReply ? InsulationResistanceAddressTable.AckTesting : 0));
    public bool IsValidAck => true;
    public bool IsBusy => TriggerReply;
    public bool IsResultReady => TestComplete;
}

public sealed class InsulationResistancePlcHandshake
{
    private readonly IPlcWordAccess _plc;
    private readonly InsulationResistancePlcStationConfig _config;

    public InsulationResistancePlcHandshake(IPlcWordAccess plc, InsulationResistancePlcStationConfig config)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public static InsulationResistancePlcHandshake CreateForStation(IPlcWordAccess plc, int plcStationNumber) =>
        new(plc, InsulationResistancePlcStationMap.Resolve(plcStationNumber));

    public InsulationResistancePlcStationConfig Config => _config;
    public string RequestAddress => _plc.Word(_config.RequestWord, 0);
    public string AckWordAddress => _plc.Word(_config.AckWord, 0);
    public string ResultWordAddress => _plc.Word(_config.ResultWord, 0);
    public string BarcodeAddress => _plc.Word(_config.BarcodeWord, 0);

    public async Task<InsulationResistancePlcSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        ushort request = await _plc.ReadWordAsync(RequestAddress, cancellationToken).ConfigureAwait(false);
        ushort ack = await _plc.ReadWordAsync(AckWordAddress, cancellationToken).ConfigureAwait(false);
        bool testComplete = PlcBitOperations.GetBit(ack, _config.TestComplete.Bit);
        bool triggerReply = PlcBitOperations.GetBit(ack, _config.TriggerReply.Bit);
        return new(PlcBitOperations.GetBit(request, _config.Trigger.Bit),
            PlcBitOperations.GetBit(request, _config.ResultReceived.Bit),
            triggerReply,
            testComplete);
    }

    public Task WriteAckAsync(ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteBitsAsync(AckWordAddress,
        [
            (_config.TestComplete.Bit, (value & InsulationResistanceAddressTable.AckResultReady) != 0),
            (_config.TriggerReply.Bit, (value & InsulationResistanceAddressTable.AckTesting) != 0)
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
            (_config.ResultOk.Bit, (value & InsulationResistanceAddressTable.ResultOk) != 0),
            (_config.ResultNg.Bit, (value & InsulationResistanceAddressTable.ResultNg) != 0)
        ], cancellationToken);

    /// <summary>点位表无独立校验失败位，校验失败以结果 NG 位回写。</summary>
    public Task WriteValidationFailAsync(CancellationToken cancellationToken = default)
        => WriteResultAsync(InsulationResistanceAddressTable.ResultNg, cancellationToken);

    public Task ClearValidationFailAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public async Task<string> ReadBarcodeAsync(int length = InsulationResistanceAddressTable.BarcodeCharCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, InsulationResistanceAddressTable.BarcodeCharCount);
        string raw = await _plc.ReadStringAsync(BarcodeAddress, length, cancellationToken).ConfigureAwait(false);
        return new string(raw.Take(length).Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray());
    }
}
