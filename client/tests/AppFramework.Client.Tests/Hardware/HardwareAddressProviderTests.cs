using AppFramework.Hardware.Addressing;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// 通用地址提供者（<see cref="HardwareAddressProvider"/>）：构造期把地址点编译为
/// 「逻辑键 → 点」与「物理地址 → 点」两张 Ordinal 字典，并单独记录心跳读/写保留键。
///
/// 为什么值得测：它是全硬件统一的地址解析层（PLC 寄存器 / 采集器通道共用），
/// 「重复声明后到者生效」「键比较为 Ordinal（区分大小写）」「心跳读写槽可缺省」
/// 这些语义一旦回归，会让读写打到错误地址或心跳探活失效，而编译期毫无察觉。
///
/// 纯函数测试，无硬件、无 UI、无数据库依赖。
/// </summary>
public sealed class HardwareAddressProviderTests
{
    private static HardwareAddressPoint Point(string key, string address, AddressAccess access = AddressAccess.ReadWrite) =>
        new(key, address, access, AddressKind.Int16);

    [Fact]
    public void TryResolve_ByLogicalKey_ReturnsDeclaredPoint()
    {
        var provider = new HardwareAddressProvider([Point("CollectFlag", "232")]);

        bool found = provider.TryResolve("CollectFlag", out HardwareAddressPoint point);

        Assert.True(found);
        Assert.Equal("232", point.Address.PhysicalAddress);
        Assert.Equal("CollectFlag", point.LogicalKey);
    }

    [Fact]
    public void TryResolve_UnknownKey_ReturnsFalse()
    {
        var provider = new HardwareAddressProvider([Point("CollectFlag", "232")]);

        Assert.False(provider.TryResolve("Missing", out _));
    }

    [Fact]
    public void TryResolveByAddress_ReturnsPoint_ForReverseLookup()
    {
        var provider = new HardwareAddressProvider([Point("CollectFlag", "232")]);

        bool found = provider.TryResolveByAddress("232", out HardwareAddressPoint point);

        Assert.True(found);
        Assert.Equal("CollectFlag", point.LogicalKey);
    }

    [Fact]
    public void DuplicateLogicalKey_LastDeclarationWins()
    {
        var provider = new HardwareAddressProvider([Point("A", "1"), Point("A", "2")]);

        Assert.True(provider.TryResolve("A", out HardwareAddressPoint point));
        Assert.Equal("2", point.Address.PhysicalAddress);
    }

    [Fact]
    public void DuplicatePhysicalAddress_LastDeclarationWins()
    {
        var provider = new HardwareAddressProvider([Point("K1", "9"), Point("K2", "9")]);

        Assert.True(provider.TryResolveByAddress("9", out HardwareAddressPoint point));
        Assert.Equal("K2", point.LogicalKey);
    }

    [Fact]
    public void LogicalKeyComparison_IsOrdinal_CaseSensitive()
    {
        var provider = new HardwareAddressProvider([Point("abc", "5")]);

        Assert.True(provider.TryResolve("abc", out _));
        // Ordinal 比较：大小写不同视为不同键（文档化此语义，防止误改成忽略大小写）。
        Assert.False(provider.TryResolve("ABC", out _));
    }

    [Fact]
    public void HeartbeatReadAndWriteSlots_AreCaptured_WhenDeclared()
    {
        var provider = new HardwareAddressProvider(
        [
            Point(HardwareLogicalAddress.HeartbeatRead, "100", AddressAccess.Read),
            Point(HardwareLogicalAddress.HeartbeatWrite, "101", AddressAccess.Write),
        ]);

        Assert.True(provider.TryGetHeartbeatRead(out HardwareAddress read));
        Assert.Equal("100", read.PhysicalAddress);

        Assert.True(provider.TryGetHeartbeatWrite(out HardwareAddress write));
        Assert.Equal("101", write.PhysicalAddress);
    }

    [Fact]
    public void HeartbeatSlots_AreOptional_WhenNotDeclared()
    {
        var provider = new HardwareAddressProvider([Point("CollectFlag", "232")]);

        Assert.False(provider.TryGetHeartbeatRead(out _));
        Assert.False(provider.TryGetHeartbeatWrite(out _));
    }

    [Fact]
    public void Count_ReflectsDeclaredPoints()
    {
        var provider = new HardwareAddressProvider([Point("A", "1"), Point("B", "2"), Point("C", "3")]);

        Assert.Equal(3, provider.Count);
    }
}
