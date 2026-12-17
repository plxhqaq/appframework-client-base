using System.Text;
using AppFramework.Hardware.Instrument.TH2690;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

/// <summary>
/// TH2690 受控测量序列：按顺序配置、加压、取数，
/// 且无论成功失败都必须以安全停止收尾。
/// </summary>
public sealed class Th2690MeasurementSequenceTests
{
    private static Th2690MeasurementRequest Request(double volts = 5, int sourceRange = 1, bool interlock = false) =>
        new(volts, sourceRange, "HIGHZ", "CCOM", "HIGH", 1, "MID", "VM", 0, 0, interlock);

    [Fact]
    public async Task Measurement_ConfiguresBeforeEnergizing_AndAlwaysStopsSafely()
    {
        int timeQueryCount = 0;
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            if (command == Th2690Commands.FetchTimeQuery)
            {
                timeQueryCount++;
                stream.Enqueue(timeQueryCount == 1 ? "2026/12/07 13:57:03\n" : "2026/12/07 13:57:04\n");
                return Task.CompletedTask;
            }

            Respond(stream, command);
            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        Th2690MeasurementOutcome outcome = await device.ExecuteMeasurementAsync(Request());

        Assert.Contains("1.00E+06", outcome.RawResponse);
        Assert.Equal("2026/12/07 13:57:03", outcome.TimeBefore);
        Assert.Equal("2026/12/07 13:57:04", outcome.TimeAfter);

        List<string> commands = [.. stream.Commands];
        int configIndex = commands.IndexOf("FUNC:FUNC RES");
        int ammeterOnIndex = commands.IndexOf("FUNC:AMMET ON");
        int sourceOnIndex = commands.IndexOf("FUNC:SRC ON");
        int runIndex = commands.IndexOf("FUNC:RUN");

        Assert.True(configIndex >= 0 && ammeterOnIndex > configIndex, "配置必须先于加压");
        Assert.True(sourceOnIndex > ammeterOnIndex, "先开电流表再开电压源");
        Assert.True(runIndex > sourceOnIndex, "触发必须在加压之后");

        // 末三条必须是安全停止序列
        Assert.Equal(Th2690Commands.SafetyStopSequence, commands.TakeLast(3));
    }

    [Fact]
    public async Task Measurement_SkipsSourceOffAndVoltagePrechecks()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            if (command == Th2690Commands.SourceFunctionQuery) stream.Enqueue("ON\n");
            else if (command == Th2690Commands.SourceValueQuery) stream.Enqueue("50.00\n");
            else Respond(stream, command);
            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        Th2690MeasurementOutcome outcome = await device.ExecuteMeasurementAsync(Request());

        Assert.Contains("1.00E+06", outcome.RawResponse);
        Assert.Contains("FUNC:SRC ON", stream.Commands);
        Assert.Contains("FUNC:RUN", stream.Commands);
        Assert.DoesNotContain(Th2690Commands.SourceFunctionQuery, stream.Commands);
        Assert.DoesNotContain(Th2690Commands.SourceValueQuery, stream.Commands);
        Assert.DoesNotContain(Th2690Commands.InterlockQuery, stream.Commands);
        Assert.Equal(Th2690Commands.SafetyStopSequence, stream.Commands.TakeLast(3));
    }

    [Fact]
    public async Task Measurement_SkipsInterlockPrecheckForHighVoltage()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            if (command == Th2690Commands.InterlockQuery) stream.Enqueue("OFF\n");
            else Respond(stream, command);
            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        Th2690MeasurementOutcome outcome = await device.ExecuteMeasurementAsync(
            Request(volts: 100, sourceRange: 2, interlock: true));

        Assert.Contains("1.00E+06", outcome.RawResponse);
        Assert.Contains("FUNC:SRC ON", stream.Commands);
        Assert.DoesNotContain(Th2690Commands.InterlockQuery, stream.Commands);
        Assert.DoesNotContain(Th2690Commands.InterlockOn, stream.Commands);
        Assert.Equal(Th2690Commands.SafetyStopSequence, stream.Commands.TakeLast(3));
    }

    [Fact]
    public async Task GenericSend_AllowsEnergizingCommands()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            if (Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n') == Th2690Commands.IdentityQuery)
            {
                stream.Enqueue("ACME,TH2690,SN123,FW1.0\n");
            }

            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        await device.SendAsync("FUNC:SRC ON");
        await device.SendAsync("FUNC:AMMET ON");
        await device.SendAsync("FUNC:RUN");
        await device.SendAsync("SRC:VALUE 1000;FUNC:SRC ON");

        Assert.Equal(
            ["FUNC:SRC ON", "FUNC:AMMET ON", "FUNC:RUN", "SRC:VALUE 1000;FUNC:SRC ON"],
            stream.Commands.Skip(4));
    }

    private static void Respond(FakeDuplexStream stream, string command)
    {
        switch (command)
        {
            case Th2690Commands.IdentityQuery:
                stream.Enqueue("ACME,TH2690,SN123,FW1.0\n");
                break;
            case Th2690Commands.SourceFunctionQuery:
                stream.Enqueue("OFF\n");
                break;
            case Th2690Commands.SourceValueQuery:
                stream.Enqueue("5.00\n");
                break;
            case Th2690Commands.InterlockQuery:
                stream.Enqueue("ON\n");
                break;
            case Th2690Commands.FetchTimeQuery:
                stream.Enqueue("2026/12/07 13:57:03\n");
                break;
            case Th2690Commands.FetchAllWithStatusQuery:
                stream.Enqueue("3.06E+00,1.99E-05,0.00E+00,1.00E+06,2026/12/07 13:57:04,2.00E+01,--.--,2.43E+01,2.64E-01,0\n");
                break;
            default:
                break;
        }
    }
}
