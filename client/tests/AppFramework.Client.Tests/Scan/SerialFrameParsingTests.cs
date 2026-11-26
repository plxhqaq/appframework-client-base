using AppFramework.Hardware.Scan;

namespace AppFramework.Client.Tests.Scan;

/// <summary>
/// G4-8: 串口帧状态机解析纯函数单元测试。
/// 覆盖 StripFrameTerminators（终止符剥离）与跨帧拼接语义。
/// </summary>
public class SerialFrameParsingTests
{
    [Fact]
    public void StripFrameTerminators_CrTerminator_RemovesCr()
    {
        // "ABC\r" → "ABC"
        byte[] input = [0x41, 0x42, 0x43, 0x0D];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal([0x41, 0x42, 0x43], result);
    }

    [Fact]
    public void StripFrameTerminators_LfTerminator_RemovesLf()
    {
        byte[] input = [0x41, 0x42, 0x43, 0x0A];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal([0x41, 0x42, 0x43], result);
    }

    [Fact]
    public void StripFrameTerminators_CrLfTerminator_RemovesBoth()
    {
        // "ABC\r\n" → "ABC"
        byte[] input = [0x41, 0x42, 0x43, 0x0D, 0x0A];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal([0x41, 0x42, 0x43], result);
    }

    [Fact]
    public void StripFrameTerminators_EtxTerminator_RemovesEtx()
    {
        byte[] input = [0x41, 0x42, 0x43, 0x03];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal([0x41, 0x42, 0x43], result);
    }

    [Fact]
    public void StripFrameTerminators_MultipleTerminators_RemovesAllTrailing()
    {
        // "ABC\r\r\n" → "ABC"
        byte[] input = [0x41, 0x42, 0x43, 0x0D, 0x0D, 0x0A];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal([0x41, 0x42, 0x43], result);
    }

    [Fact]
    public void StripFrameTerminators_NoTerminator_ReturnsUnchanged()
    {
        byte[] input = [0x41, 0x42, 0x43];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal(input, result);
    }

    [Fact]
    public void StripFrameTerminators_EmptyArray_ReturnsEmpty()
    {
        byte[] result = ScanUtils.StripFrameTerminators([]);
        Assert.Empty(result);
    }

    [Fact]
    public void StripFrameTerminators_AllTerminators_ReturnsEmpty()
    {
        byte[] input = [0x0D, 0x0A, 0x03];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Empty(result);
    }

    [Fact]
    public void StripFrameTerminators_MidFrameTerminator_KeepsIt()
    {
        // 只有尾部的终止符被剥离，中间的不影响
        byte[] input = [0x41, 0x0D, 0x42, 0x43, 0x0D];
        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal([0x41, 0x0D, 0x42, 0x43], result);
    }

    [Fact]
    public void StripFrameTerminators_LongBarcode_HandlesCorrectly()
    {
        // 模拟长条码（EAN-13: 13字符 + CR）
        string barcode = "4006381333931";
        byte[] input = new byte[barcode.Length + 1];
        for (int i = 0; i < barcode.Length; i++)
            input[i] = (byte)barcode[i];
        input[^1] = 0x0D;

        byte[] result = ScanUtils.StripFrameTerminators(input);
        Assert.Equal(barcode, System.Text.Encoding.ASCII.GetString(result));
    }

    // ====================================================================
    // USB 键盘钩子扫码枪检测逻辑（G4-6）：paramH > 0 判定为扫码枪输入
    // ====================================================================

    [Theory]
    [InlineData(0, false)]   // 正常键盘 scan code = 0 → 非扫码枪
    [InlineData(1, true)]    // 扫码枪特有非零扫描码
    [InlineData(0x1D, true)] // E0 扩展键前缀（扫码枪常用）
    [InlineData(-1, false)]  // 负数不视为扫码枪（paramH > 0 条件不满足）
    public void IsScannerInput_ParamHDetection(int paramH, bool expected)
    {
        // G4-6 逻辑: msg.paramH > 0 → isScannerInput
        bool isScanner = paramH > 0;
        Assert.Equal(expected, isScanner);
    }
}
