using AppFramework.Hardware.DataAcquisition.FY072;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// Fy072 UDP 帧编解码与 CRC（<see cref="Fy072UdpCollector.BuildFrame"/> /
/// <see cref="Fy072UdpCollector.TryValidateFrame"/>，CRC-16/MODBUS）。
///
/// 为什么值得测：帧头/帧长/CRC 是设备通讯的线上契约；CRC 若被弱化或帧长口径漂移，
/// 会让坏帧被误接受或好帧被拒——这类回归只有对编解码做纯函数往返测试才能稳定捕获（覆盖 F6）。
///
/// 两个方法均为 public static，纯函数，不触碰 socket/UI/数据库。
/// </summary>
public sealed class Fy072FrameCodecTests
{
    [Fact]
    public void BuildFrame_ThenTryValidate_RoundTrips()
    {
        byte[] data = [1, 2, 3, 4];

        byte[] frame = Fy072UdpCollector.BuildFrame(0x10, data);
        bool ok = Fy072UdpCollector.TryValidateFrame(frame, out byte cmd, out byte[] parsed);

        Assert.True(ok);
        Assert.Equal(0x10, cmd);
        Assert.Equal(data, parsed);
    }

    [Fact]
    public void BuildFrame_WithEmptyData_RoundTrips()
    {
        byte[] frame = Fy072UdpCollector.BuildFrame(0x20, []);
        bool ok = Fy072UdpCollector.TryValidateFrame(frame, out byte cmd, out byte[] parsed);

        Assert.True(ok);
        Assert.Equal(0x20, cmd);
        Assert.Empty(parsed);
    }

    [Fact]
    public void CorruptedPayloadByte_FailsCrc()
    {
        byte[] frame = Fy072UdpCollector.BuildFrame(0x10, [1, 2, 3, 4]);
        frame[6] ^= 0xFF; // 篡改首个数据字节，CRC 应失配

        Assert.False(Fy072UdpCollector.TryValidateFrame(frame, out _, out _));
    }

    [Fact]
    public void CorruptedCrc_FailsValidation()
    {
        byte[] frame = Fy072UdpCollector.BuildFrame(0x10, [9, 9]);
        frame[^1] ^= 0xFF; // 篡改 CRC 高字节

        Assert.False(Fy072UdpCollector.TryValidateFrame(frame, out _, out _));
    }

    [Fact]
    public void WrongHeader_FailsValidation()
    {
        byte[] frame = Fy072UdpCollector.BuildFrame(0x10, [1, 2]);
        frame[0] = 0x00; // 破坏帧头 AA

        Assert.False(Fy072UdpCollector.TryValidateFrame(frame, out _, out _));
    }

    [Fact]
    public void TruncatedFrame_FailsValidation()
    {
        byte[] frame = Fy072UdpCollector.BuildFrame(0x10, new byte[4]); // 合法长度 12
        byte[] truncated = frame[..5]; // 短于 8 字节下界

        Assert.False(Fy072UdpCollector.TryValidateFrame(truncated, out _, out _));
    }

    [Fact]
    public void LengthFieldMismatch_FailsValidation()
    {
        byte[] frame = Fy072UdpCollector.BuildFrame(0x10, [1, 2, 3]);
        frame[3] = (byte)(frame[3] + 1); // 帧长低字节与实际长度不符

        Assert.False(Fy072UdpCollector.TryValidateFrame(frame, out _, out _));
    }
}
