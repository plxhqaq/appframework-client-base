using System.Text;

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

/// <summary>子站握手协议读写（地址由子站 AddressStart 决定）。</summary>
public sealed class InternalResistancePlcHandshake
{
    private readonly IPlcWordAccess _plc;

    public InternalResistancePlcHandshake(IPlcWordAccess plc, int addressStart)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        AddressStart = addressStart;
    }

    public int AddressStart { get; }

    public string StartRequestAddress => InternalResistanceAddressTable.Word(AddressStart, InternalResistanceAddressTable.StartRequestWordOffset);
    public string AckWordAddress => InternalResistanceAddressTable.Word(AddressStart, InternalResistanceAddressTable.AckWordOffset);
    public string ResultWordAddress => InternalResistanceAddressTable.Word(AddressStart, InternalResistanceAddressTable.ResultWordOffset);
    public string BarcodeAddress => InternalResistanceAddressTable.Word(AddressStart, InternalResistanceAddressTable.BarcodeWordOffset);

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
