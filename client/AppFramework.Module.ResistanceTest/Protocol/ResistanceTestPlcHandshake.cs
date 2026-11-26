using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Protocol;

/// <summary>
/// 基恩士 MC 整字协议唯一地址表：DM{b+1}.0 启动、.1 复位，DM{b+10}=0/1/2，
/// DM{b+13}=结果，DM{b+20} 条码。站号不参与任何地址计算。
/// </summary>
public static class ResistanceTestAddressTable
{
    public const int BlockWords = 32;
    public const int StartRequestWordOffset = 1;
    public const int AckWordOffset = 10;
    public const int ResultWordOffset = 13;
    public const int BarcodeWordOffset = 20;
    public const int BarcodeCharCount = 24;
    public const ushort AckIdle = 0;
    public const ushort AckTesting = 2;
    public const ushort AckResultReady = 1;
    public const ushort ResultOk = 1;
    public const ushort ResultNg = 2;

    public static string Word(int addressStart, int offset) => $"DM{addressStart + offset}";

    public static IReadOnlyList<ResistanceTestAddressEntry> ForSubStation(ResistanceTestSubStation sub) =>
    [
        new("StartRequest", "RT_Addr_StartRequest", Word(sub.AddressStart, 1), "bit0"),
        new("ResetRequest", "RT_Addr_ResetRequest", Word(sub.AddressStart, 1), "bit1"),
        new("AckWord", "RT_Addr_AckWord", Word(sub.AddressStart, 10), "ushort"),
        new("ResultWord", "RT_Addr_ResultWord", Word(sub.AddressStart, 13), "ushort"),
        new("Barcode", "RT_Addr_Barcode", Word(sub.AddressStart, 20), "string24")
    ];
}

public sealed record ResistanceTestAddressEntry(string Key, string DescriptionKey, string Address, string DataType);

public readonly record struct ResistanceTestPlcSnapshot(bool StartRequest, bool ResetRequest, ushort AckWord)
{
    public bool IsValidAck => AckWord is ResistanceTestAddressTable.AckIdle
        or ResistanceTestAddressTable.AckTesting or ResistanceTestAddressTable.AckResultReady;
    public bool IsBusy => AckWord == ResistanceTestAddressTable.AckTesting;
    public bool IsResultReady => AckWord == ResistanceTestAddressTable.AckResultReady;
}

public sealed class ResistanceTestPlcHandshake
{
    private readonly IPlcWordAccess _plc;
    private readonly int _addressStart;

    public ResistanceTestPlcHandshake(IPlcWordAccess plc, int addressStart)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        _addressStart = addressStart;
    }

    public int AddressStart => _addressStart;
    public string RequestAddress => ResistanceTestAddressTable.Word(_addressStart, 1);
    public string AckWordAddress => ResistanceTestAddressTable.Word(_addressStart, 10);
    public string ResultWordAddress => ResistanceTestAddressTable.Word(_addressStart, 13);
    public string BarcodeAddress => ResistanceTestAddressTable.Word(_addressStart, 20);

    public async Task<ResistanceTestPlcSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        ushort request = await _plc.ReadWordAsync(RequestAddress, cancellationToken).ConfigureAwait(false);
        ushort ack = await _plc.ReadWordAsync(AckWordAddress, cancellationToken).ConfigureAwait(false);
        return new((request & 1) != 0, (request & 2) != 0, ack);
    }

    public Task WriteAckAsync(ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteWordAsync(AckWordAddress, value, cancellationToken);
    public Task WriteResultAsync(ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteWordAsync(ResultWordAddress, value, cancellationToken);

    public async Task<string> ReadBarcodeAsync(int length = ResistanceTestAddressTable.BarcodeCharCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, ResistanceTestAddressTable.BarcodeCharCount);
        string raw = await _plc.ReadStringAsync(BarcodeAddress, length, cancellationToken).ConfigureAwait(false);
        return new string(raw.Take(length).Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray());
    }
}
