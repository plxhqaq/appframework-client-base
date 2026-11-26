using System.IO.Ports;
using AppFramework.Hardware.Instrument.TH9110;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// TH9110 串口参数解析 <see cref="Th9110ConnectionOptions"/> 的纯函数护栏
/// （工位仪器绑定后串口参数全量可配：数据位/停止位/校验位/流控）。
///
/// 为什么值得测：解析文本来自 InstrumentSettings.json（用户手改/旧版配置回填均可能非法），
/// 非法值必须静默回退仪表默认档（8/One/None/None）且大小写不敏感；
/// 回退方向错（如非法校验位解析成 Odd）表现为「现场莫名连不通」，极难排查。
/// </summary>
public sealed class Th9110ConnectionOptionsTests
{
    // ---- ParseDataBits（5-8；非法回退 8） ----

    [Theory]
    [InlineData("5", 5)]
    [InlineData("6", 6)]
    [InlineData("7", 7)]
    [InlineData("8", 8)]
    [InlineData(" 7 ", 7)]
    public void ParseDataBits_ValidValuesAreKept(string text, int expected)
        => Assert.Equal(expected, Th9110ConnectionOptions.ParseDataBits(text));

    [Theory]
    [InlineData("4")]
    [InlineData("9")]
    [InlineData("abc")]
    [InlineData("")]
    public void ParseDataBits_OutOfRangeOrNaN_FallsBackToEight(string text)
        => Assert.Equal(8, Th9110ConnectionOptions.ParseDataBits(text));

    // ---- ParseStopBits（1/1.5/2；非法回退 One） ----

    [Theory]
    [InlineData("1", StopBits.One)]
    [InlineData("One", StopBits.One)]
    [InlineData("ONE", StopBits.One)]
    [InlineData("1.5", StopBits.OnePointFive)]
    [InlineData("OnePointFive", StopBits.OnePointFive)]
    [InlineData("2", StopBits.Two)]
    [InlineData("two", StopBits.Two)]
    public void ParseStopBits_AcceptsNumericAndNameForms(string text, StopBits expected)
        => Assert.Equal(expected, Th9110ConnectionOptions.ParseStopBits(text));

    [Theory]
    [InlineData("0")]
    [InlineData("3")]
    [InlineData("xxx")]
    [InlineData("")]
    public void ParseStopBits_Invalid_FallsBackToOne(string text)
        => Assert.Equal(StopBits.One, Th9110ConnectionOptions.ParseStopBits(text));

    // ---- ParseParity（None/Odd/Even/Mark/Space；非法回退 None） ----

    [Theory]
    [InlineData("None", Parity.None)]
    [InlineData("odd", Parity.Odd)]
    [InlineData("EVEN", Parity.Even)]
    [InlineData("Mark", Parity.Mark)]
    [InlineData("space", Parity.Space)]
    public void ParseParity_AcceptsKnownNamesCaseInsensitive(string text, Parity expected)
        => Assert.Equal(expected, Th9110ConnectionOptions.ParseParity(text));

    [Theory]
    [InlineData("none2")]
    [InlineData("xnor")]
    [InlineData("")]
    public void ParseParity_Invalid_FallsBackToNone(string text)
        => Assert.Equal(Parity.None, Th9110ConnectionOptions.ParseParity(text));

    // ---- ParseHandshake（None/XOnXOff/RequestToSend/RequestToSendXOnXOff；非法回退 None） ----

    [Theory]
    [InlineData("XOnXOff", Handshake.XOnXOff)]
    [InlineData("xonxoff", Handshake.XOnXOff)]
    [InlineData("XON/XOFF", Handshake.XOnXOff)]
    [InlineData("RequestToSend", Handshake.RequestToSend)]
    [InlineData("rts", Handshake.RequestToSend)]
    [InlineData("RTS/CTS", Handshake.RequestToSend)]
    [InlineData("RequestToSendXOnXOff", Handshake.RequestToSendXOnXOff)]
    [InlineData("rtsctsxonxoff", Handshake.RequestToSendXOnXOff)]
    [InlineData("rts/cts+xon/xoff", Handshake.RequestToSendXOnXOff)]
    public void ParseHandshake_AcceptsNameAndShorthandForms(string text, Handshake expected)
        => Assert.Equal(expected, Th9110ConnectionOptions.ParseHandshake(text));

    [Theory]
    [InlineData("both")]
    [InlineData("")]
    public void ParseHandshake_Invalid_FallsBackToNone(string text)
        => Assert.Equal(Handshake.None, Th9110ConnectionOptions.ParseHandshake(text));
}
