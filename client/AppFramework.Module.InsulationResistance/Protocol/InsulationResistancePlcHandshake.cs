using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Protocol;

/// <summary>
/// 整字协议唯一地址表：偏移 +1 启动（bit0）/复位（bit1）、+10 应答 0/1/2、+13 结果、+20 条码；
/// 地址串按 PLC 类型生成（基恩士 <c>DM{b+偏移}</c>，Modbus 纯数字）；块基址按 PLC 工位号查写死映射。
/// </summary>
public static class InsulationResistanceAddressTable
{
    public const int BlockWords = 32;
    public const int StartRequestWordOffset = 1;
    public const int AckWordOffset = 10;
    public const int ResultWordOffset = 13;
    public const int ValidationFailWordOffset = 14;
    public const int BarcodeWordOffset = 20;
    public const int BarcodeCharCount = 24;
    public const ushort AckIdle = 0;
    public const ushort AckTesting = 2;
    public const ushort AckResultReady = 1;
    public const ushort ResultOk = 1;
    public const ushort ResultNg = 2;

    /// <summary>按 PLC 类型生成地址串（基恩士 DM / Modbus 纯数字）。</summary>
    public static string Word(string? plcTypeId, int addressStart, int offset)
        => PlcAddressFormat.Word(plcTypeId, addressStart, offset);

    public static IReadOnlyList<InsulationResistanceAddressEntry> ForStation(
        int plcStationNumber, string? plcTypeId = null) =>
        ForAddressStart(InsulationResistancePlcStationMap.Resolve(plcStationNumber).AddressStart, plcTypeId);

    public static IReadOnlyList<InsulationResistanceAddressEntry> ForAddressStart(
        int addressStart, string? plcTypeId = null) =>
    [
        new("StartRequest", "RT_Addr_StartRequest", Word(plcTypeId, addressStart, 1), "bit0"),
        new("ResetRequest", "RT_Addr_ResetRequest", Word(plcTypeId, addressStart, 1), "bit1"),
        new("AckWord", "RT_Addr_AckWord", Word(plcTypeId, addressStart, 10), "ushort"),
        new("ResultWord", "RT_Addr_ResultWord", Word(plcTypeId, addressStart, 13), "ushort"),
        new("ValidationFail", "RT_Addr_ValidationFail", Word(plcTypeId, addressStart, 14), "bit0"),
        new("Barcode", "RT_Addr_Barcode", Word(plcTypeId, addressStart, 20), "string24")
    ];
}

public sealed record InsulationResistanceAddressEntry(string Key, string DescriptionKey, string Address, string DataType);

public readonly record struct InsulationResistancePlcSnapshot(bool StartRequest, bool ResetRequest, ushort AckWord)
{
    public bool IsValidAck => AckWord is InsulationResistanceAddressTable.AckIdle
        or InsulationResistanceAddressTable.AckTesting or InsulationResistanceAddressTable.AckResultReady;
    public bool IsBusy => AckWord == InsulationResistanceAddressTable.AckTesting;
    public bool IsResultReady => AckWord == InsulationResistanceAddressTable.AckResultReady;
}

public sealed class InsulationResistancePlcHandshake
{
    private readonly IPlcWordAccess _plc;
    private readonly int _addressStart;

    public InsulationResistancePlcHandshake(IPlcWordAccess plc, int addressStart)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        _addressStart = addressStart;
    }

    public static InsulationResistancePlcHandshake CreateForStation(IPlcWordAccess plc, int plcStationNumber) =>
        new(plc, InsulationResistancePlcStationMap.Resolve(plcStationNumber).AddressStart);

    public int AddressStart => _addressStart;
    public string RequestAddress => _plc.Word(_addressStart, 1);
    public string AckWordAddress => _plc.Word(_addressStart, 10);
    public string ResultWordAddress => _plc.Word(_addressStart, 13);
    public string ValidationFailWordAddress => _plc.Word(_addressStart, 14);
    public string BarcodeAddress => _plc.Word(_addressStart, 20);

    public async Task<InsulationResistancePlcSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        ushort request = await _plc.ReadWordAsync(RequestAddress, cancellationToken).ConfigureAwait(false);
        ushort ack = await _plc.ReadWordAsync(AckWordAddress, cancellationToken).ConfigureAwait(false);
        return new((request & 1) != 0, (request & 2) != 0, ack);
    }

    public Task WriteAckAsync(ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteWordAsync(AckWordAddress, value, cancellationToken);
    public Task WriteResultAsync(ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteWordAsync(ResultWordAddress, value, cancellationToken);

    public async Task WriteValidationFailAsync(CancellationToken cancellationToken = default)
    {
        ushort word = await _plc.ReadWordAsync(ValidationFailWordAddress, cancellationToken).ConfigureAwait(false);
        await _plc.WriteWordAsync(ValidationFailWordAddress, PlcBitOperations.SetBit(word, 0), cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearValidationFailAsync(CancellationToken cancellationToken = default)
    {
        ushort word = await _plc.ReadWordAsync(ValidationFailWordAddress, cancellationToken).ConfigureAwait(false);
        if (!PlcBitOperations.GetBit(word, 0))
        {
            return;
        }
        await _plc.WriteWordAsync(ValidationFailWordAddress, PlcBitOperations.ClearBit(word, 0), cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> ReadBarcodeAsync(int length = InsulationResistanceAddressTable.BarcodeCharCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, InsulationResistanceAddressTable.BarcodeCharCount);
        string raw = await _plc.ReadStringAsync(BarcodeAddress, length, cancellationToken).ConfigureAwait(false);
        return new string(raw.Take(length).Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray());
    }
}
