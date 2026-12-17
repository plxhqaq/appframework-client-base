using System.Text;
using AppFramework.Hardware.Instrument.TH2690;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

/// <summary>TH2690 自动返回测量：直接加压、异步收帧、收尾固定关源并关闭自动返回。</summary>
public sealed class Th2690AutoReturnSequenceTests
{
    private static Th2690AutoReturnRequest Request(bool interlock = false, int maxMs = 2000) =>
        new(0, 0, interlock, TimeSpan.FromMilliseconds(maxMs));

    [Fact]
    public async Task AutoReturn_EnergizesInOrder_CapturesFrames_AndCleansUp()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            switch (command)
            {
                case Th2690Commands.IdentityQuery:
                    stream.Enqueue("ACME,TH2690,SN123,FW1.0\n");
                    break;
                case Th2690Commands.SourceFunctionQuery:
                    stream.Enqueue("OFF\n");
                    break;
                case Th2690Commands.AutoReturnQuery:
                    stream.Enqueue("ON\n");
                    break;
                case Th2690Commands.InterlockQuery:
                    stream.Enqueue("ON\n");
                    break;
                case "FUNC:RUN":
                    stream.Enqueue("1,2,3,4,5,6,1.00E+09,8,9,10,11,12,0\n");
                    stream.Enqueue("1,2,3,4,5,6,2.00E+09,8,9,10,11,12,0\n");
                    break;
            }
            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        List<string> received = [];
        Th2690AutoReturnOutcome outcome = await device.ExecuteAutoReturnMeasurementAsync(Request(), frame =>
        {
            received.Add(frame);
            return received.Count >= 2;
        });

        Assert.Equal(2, outcome.RawFrames.Count);
        Assert.Equal(2, received.Count);
        List<string> commands = [.. stream.Commands];
        int ammeter = commands.IndexOf("FUNC:AMMET ON");
        int source = commands.IndexOf("FUNC:SRC ON");
        int run = commands.IndexOf("FUNC:RUN");
        Assert.True(ammeter > 0 && source > ammeter && run > source);
        Assert.Equal(Th2690Commands.AutoReturnCleanupSequence, commands.TakeLast(4));
    }

    [Fact]
    public async Task AutoReturn_CallbackFailure_StillCleansUp()
    {
        FakeDuplexStream stream = CreateResponder(emitFrames: true);
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            device.ExecuteAutoReturnMeasurementAsync(Request(), _ => throw new InvalidOperationException("帧回调异常")));

        Assert.Equal(Th2690Commands.AutoReturnCleanupSequence, stream.Commands.TakeLast(4));
    }

    [Fact]
    public async Task AutoReturn_EnergizesEvenWhenAutoReturnQueryReportsOff()
    {
        FakeDuplexStream stream = CreateResponder(autoReturnOn: false);
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        Th2690AutoReturnOutcome outcome = await device.ExecuteAutoReturnMeasurementAsync(Request(maxMs: 120));

        Assert.Empty(outcome.RawFrames);
        Assert.Contains("FUNC:SRC ON", stream.Commands);
        Assert.Contains("FUNC:RUN", stream.Commands);
        Assert.DoesNotContain(Th2690Commands.AutoReturnQuery, stream.Commands);
        Assert.Equal(Th2690Commands.AutoReturnCleanupSequence, stream.Commands.TakeLast(4));
    }

    [Fact]
    public async Task AutoReturn_EnergizesHighVoltageWithoutInterlockPrecheck()
    {
        FakeDuplexStream stream = CreateResponder(interlockOn: false);
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        Th2690AutoReturnOutcome outcome = await device.ExecuteAutoReturnMeasurementAsync(
            Request(interlock: true, maxMs: 120));

        Assert.Empty(outcome.RawFrames);
        Assert.Contains("FUNC:SRC ON", stream.Commands);
        Assert.DoesNotContain(Th2690Commands.InterlockQuery, stream.Commands);
        Assert.DoesNotContain(Th2690Commands.InterlockOn, stream.Commands);
        Assert.Equal(Th2690Commands.AutoReturnCleanupSequence, stream.Commands.TakeLast(4));
    }

    [Fact]
    public async Task AutoReturn_NoFramesWithinWindow_ReturnsEmptyAndCleansUp()
    {
        FakeDuplexStream stream = CreateResponder();
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        Th2690AutoReturnOutcome outcome = await device.ExecuteAutoReturnMeasurementAsync(Request(maxMs: 120));

        Assert.Empty(outcome.RawFrames);
        Assert.Equal(Th2690Commands.AutoReturnCleanupSequence, stream.Commands.TakeLast(4));
    }

    private static FakeDuplexStream CreateResponder(bool autoReturnOn = true, bool interlockOn = true,
        bool emitFrames = false)
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            switch (command)
            {
                case Th2690Commands.IdentityQuery:
                    stream.Enqueue("ACME,TH2690,SN123,FW1.0\n");
                    break;
                case Th2690Commands.SourceFunctionQuery:
                    stream.Enqueue("OFF\n");
                    break;
                case Th2690Commands.AutoReturnQuery:
                    stream.Enqueue(autoReturnOn ? "ON\n" : "OFF\n");
                    break;
                case Th2690Commands.InterlockQuery:
                    stream.Enqueue(interlockOn ? "ON\n" : "OFF\n");
                    break;
                case "FUNC:RUN" when emitFrames:
                    stream.Enqueue("1,2,3,4,5,6,1.00E+09,8,9,10,11,12,0\n");
                    break;
            }
            return Task.CompletedTask;
        });
        return stream;
    }
}
