using AppFramework.Module.RightWiperMotor.Hardware;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class AdbDjiBoardClientTests
{
    [Fact]
    public void ParseResponse_SuccessWithDussInitErrorLines_ReturnsValue()
    {
        const string raw = """
            1970-01-01 00:00:32.287  2893  2893 DUSS44 :json_file_name: /system/etc/dji.json
            1970-01-01 00:00:32.298  2893  2893 DUSS44 :Can't get default_module, so enable all to default_level
            1970-01-01 00:00:32.298  2893  2893 DUSS44 :dlsym duss_hal_attach_codec_venc error: undefined symbol: duss_hal_attach_codec_venc
            1970-01-01 00:00:32.299  2893  2893 DUSS44 :dlsym duss_hal_detach_codec_venc error: undefined symbol: duss_hal_detach_codec_venc
            Send message, from machine 0 host 1e00, to machine 0 host 0306, msg_id: 000300f9, attrib: 00001040, len: 8, seq_id: 1, data:
              a0 c8 c4 8d 4c 1d 00 00 
            Resp message, len = 9, data:
              00 a0 c8 c4 8d 4c 1d 00 00 
            """;

        Assert.Equal(7500, AdbDjiBoardClient.ParseResponse(raw));
    }

    [Fact]
    public void ParseResponse_ProductLayoutEcho_ReturnsWrittenValue()
    {
        const string raw = """
            Send message, from machine 0 host 1e00, to machine 0 host 0306, msg_id: 000300f9, attrib: 00001040, len: 8, seq_id: 1, data:
              5b 56 fe 82 01 00 00 00 
            Resp message, len = 9, data:
              00 5b 56 fe 82 01 00 00 00 
            """;

        Assert.Equal(1, AdbDjiBoardClient.ParseResponse(raw));
    }

    [Fact]
    public void ParseResponse_FailureMarkerInsideRespSection_Throws()
    {
        const string raw = """
            Send message, from machine 0 host 1e00, to machine 0 host 0306, msg_id: 000300f9, attrib: 00001040, len: 8, seq_id: 1, data:
              5b 56 fe 82 01 00 00 00 
            Resp message, len = 1, data:
              01 
            operation fail
            """;

        InvalidDataException ex = Assert.Throws<InvalidDataException>(
            () => AdbDjiBoardClient.ParseResponse(raw));
        Assert.Contains("operation fail", ex.Message);
    }

    [Fact]
    public void ParseResponse_MissingRespMessage_Throws()
    {
        const string raw = "error: device offline";

        InvalidDataException ex = Assert.Throws<InvalidDataException>(
            () => AdbDjiBoardClient.ParseResponse(raw));
        Assert.Contains("error: device offline", ex.Message);
    }

    [Fact]
    public void ParseResponse_Empty_Throws()
    {
        Assert.Throws<InvalidDataException>(() => AdbDjiBoardClient.ParseResponse("  "));
    }
}
