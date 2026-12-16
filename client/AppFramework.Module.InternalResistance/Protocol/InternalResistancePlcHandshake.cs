using System.Text;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>一次握手读数快照（启动/复位请求来自同一字的 bit0/bit1）。</summary>
public readonly record struct InternalResistancePlcSnapshot(
    bool StartRequest,
    bool ResetRequest,
    ushort AckWord)
{
    public bool IsValidAck => AckWord is InternalResistanceAddressTable.AckIdle
        or InternalResistanceAddressTable.AckTesting or InternalResistanceAddressTable.AckResultReady;
    public bool IsBusy => AckWord == InternalResistanceAddressTable.AckTesting;
    public bool IsResultReady => AckWord == InternalResistanceAddressTable.AckResultReady;
}

/// <summary>子站握手协议读写（地址块基址由 PLC 工位号映射写死）。</summary>
public sealed class InternalResistancePlcHandshake
{
    private readonly IPlcWordAccess _plc;

    public InternalResistancePlcHandshake(IPlcWordAccess plc, int addressStart)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        AddressStart = addressStart;
    }

    public static InternalResistancePlcHandshake CreateForStation(IPlcWordAccess plc, int plcStationNumber) =>
        new(plc, InternalResistancePlcStationMap.Resolve(plcStationNumber).AddressStart);

    public int AddressStart { get; }

    public string StartRequestAddress => _plc.Word(AddressStart, InternalResistanceAddressTable.StartRequestWordOffset);
    public string AckWordAddress => _plc.Word(AddressStart, InternalResistanceAddressTable.AckWordOffset);
    public string ResultWordAddress => _plc.Word(AddressStart, InternalResistanceAddressTable.ResultWordOffset);
    public string ValidationFailWordAddress => _plc.Word(AddressStart, InternalResistanceAddressTable.ValidationFailWordOffset);
    public string BarcodeAddress => _plc.Word(AddressStart, InternalResistanceAddressTable.BarcodeWordOffset);

    public async Task<InternalResistancePlcSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        ushort request = await _plc.ReadWordAsync(StartRequestAddress, cancellationToken).ConfigureAwait(false);
        ushort ack = await _plc.ReadWordAsync(AckWordAddress, cancellationToken).ConfigureAwait(false);

        return new InternalResistancePlcSnapshot(
            StartRequest: (request & 0b01) != 0,
            ResetRequest: (request & 0b10) != 0,
            AckWord: ack);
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
