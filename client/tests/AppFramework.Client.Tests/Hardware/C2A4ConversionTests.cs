using AppFramework.Hardware.DataAcquisition.C2A4.Models;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// C2A4 采集卡卡侧换算 <see cref="C2A4Options"/>（纯静态方法，不触碰原生 P/Invoke）。
///
/// 重构后卡侧只做满量程线性换算：模拟量 = raw/32767*20；编码器 = 原始计数（直通）。
/// 系数/零点/行程补偿等标量换算已下沉到框架 <c>IChannelScalingService</c>，故卡侧不再有补偿项，
/// 也就无需锁定「先 ALC、加 Zero、乘 K、加 B」的旧运算次序。用例仅调用静态换算，不初始化 EtherCAT、
/// 不加载 MiniEcatLib.dll。
/// </summary>
public sealed class C2A4ConversionTests
{
    [Theory]
    [InlineData((short)0, 0.0)]
    [InlineData((short)32767, 20.0)]     // 满量程正
    [InlineData((short)-32767, -20.0)]   // 满量程负
    public void ToAnalogPhysical_FullScaleLinear(short raw, double expected)
    {
        Assert.Equal(expected, C2A4Options.ToAnalogPhysical(raw), 6);
    }

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(1234, 1234.0)]
    [InlineData(-5678, -5678.0)]
    public void ToEncoderPhysical_Identity(int raw, double expected)
    {
        Assert.Equal(expected, C2A4Options.ToEncoderPhysical(raw), 10);
    }
}
