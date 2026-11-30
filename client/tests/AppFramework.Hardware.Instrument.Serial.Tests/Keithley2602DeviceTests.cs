using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument.Keithley2602;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

public sealed class Keithley2602DeviceTests
{
    [Fact]
    public async Task Connect_HandshakesThenImmediatelyClosesBothOutputs_WithoutSettingSources()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding_ASCII(bytes).TrimEnd('\r', '\n');
            if (command == "*IDN?") stream.Enqueue("Keithley Instruments,2602\r\n");
            return Task.CompletedTask;
        });
        using Keithley2602Transport transport = new(stream);
        using Keithley2602Device device = new("k2602", new Keithley2602ConnectionOptions(), transport);

        Assert.True(await device.ConnectAsync());

        Assert.Equal(
            ["*IDN?", Keithley2602Device.SmuaOutputOff, Keithley2602Device.SmubOutputOff],
            stream.Commands);
        Assert.DoesNotContain(stream.Commands, static command => command.Contains(".source.level", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(stream.Commands, static command => command.Contains("OUTPUT_ON", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(device.LogEntries, static entry => entry.Message.Contains("[TX]", StringComparison.Ordinal));
        Assert.Contains(device.LogEntries, static entry => entry.Message.Contains("[RX]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Disconnect_AttemptsBothOutputOffAgain_BeforeClosing()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            if (Encoding_ASCII(bytes).TrimEnd('\r', '\n') == "*IDN?")
                stream.Enqueue("Keithley,2602\r\n");
            return Task.CompletedTask;
        });
        using Keithley2602Transport transport = new(stream);
        using Keithley2602Device device = new("k2602", new Keithley2602ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        await device.DisconnectAsync();

        Assert.Equal(
            ["*IDN?", Keithley2602Device.SmuaOutputOff, Keithley2602Device.SmubOutputOff,
                Keithley2602Device.SmuaOutputOff, Keithley2602Device.SmubOutputOff],
            stream.Commands);
        Assert.Equal(HardwareConnectionState.Disconnected, device.State);
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public async Task DisconnectDuringConnectFailure_DoesNotReportConnected()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        using Keithley2602Device device = new("k2602", new Keithley2602ConnectionOptions
        {
            HandshakeTimeoutMs = 100
        }, transport);

        Assert.False(await device.ConnectAsync());

        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.False(transport.IsOpen);
        Assert.DoesNotContain(stream.Commands, static command => command.Contains("OUTPUT_ON", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HandshakeOutputOffFailure_StillAttemptsBothChannels_AndClosesTransport()
    {
        bool failedSmua = false;
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding_ASCII(bytes).TrimEnd('\r', '\n');
            if (command == "*IDN?")
            {
                stream.Enqueue("Keithley,2602\r\n");
            }
            else if (command == Keithley2602Device.SmuaOutputOff && !failedSmua)
            {
                failedSmua = true;
                throw new IOException("SMUA write failed");
            }
            return Task.CompletedTask;
        });
        using Keithley2602Transport transport = new(stream);
        using Keithley2602Device device = new("k2602", new Keithley2602ConnectionOptions(), transport);

        Assert.False(await device.ConnectAsync());

        string[] commands = [.. stream.Commands];
        Assert.Equal(["*IDN?", Keithley2602Device.SmuaOutputOff], commands.Take(2));
        Assert.Contains(Keithley2602Device.SmuaOutputOff, commands.Skip(2));
        Assert.Contains(Keithley2602Device.SmubOutputOff, commands.Skip(2));
        Assert.All(commands.Skip(2), command =>
            Assert.True(command is Keithley2602Device.SmuaOutputOff or Keithley2602Device.SmubOutputOff));
        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public async Task CanceledHandshake_StillAttemptsBothOutputOff_BeforeClosing()
    {
        FakeDuplexStream stream = new((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });
        using Keithley2602Transport transport = new(stream);
        using CancellationTokenSource cancellation = new();
        transport.Trace += (_, e) =>
        {
            if (e.Direction == SerialTraceDirection.Transmit
                && Encoding_ASCII(e.Data).TrimEnd('\r', '\n') == "*IDN?")
            {
                cancellation.Cancel();
            }
        };
        using Keithley2602Device device = new("k2602", new Keithley2602ConnectionOptions(), transport);

        Assert.False(await device.ConnectAsync(cancellation.Token));

        Assert.Equal(HardwareConnectionState.Disconnected, device.State);
        Assert.Equal([Keithley2602Device.SmuaOutputOff, Keithley2602Device.SmubOutputOff], stream.Commands);
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public async Task RuntimeDisconnect_EntersFaultState_AndNeverReenablesOutput()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            if (Encoding_ASCII(bytes).TrimEnd('\r', '\n') == "*IDN?")
                stream.Enqueue("Keithley,2602\r\n");
            return Task.CompletedTask;
        });
        using Keithley2602Transport transport = new(stream);
        using Keithley2602Device device = new("k2602", new Keithley2602ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        stream.CompleteReads();
        await TestAsync.WaitUntilAsync(() => device.State == HardwareConnectionState.Error);

        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.Contains(device.LogEntries, static entry => entry.Level == HardwareLogLevel.Error);
        Assert.DoesNotContain(stream.Commands, static command => command.Contains("OUTPUT_ON", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => device.SendAsync("smua.source.output=smua.OUTPUT_ON"));
    }

    [Fact]
    public async Task HeartbeatSuppression_DoesNotSendProbe_AndLeaseIsIdempotent()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            if (Encoding_ASCII(bytes).TrimEnd('\r', '\n') == "*IDN?")
                stream.Enqueue("Keithley,2602\r\n");
            return Task.CompletedTask;
        });
        using Keithley2602Transport transport = new(stream);
        using Keithley2602Device device = new("k2602", new Keithley2602ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());
        int count = stream.Writes.Count;
        IDisposable lease = device.SuppressHeartbeat();

        Assert.True(await device.ProbeAliveAsync());
        lease.Dispose();
        lease.Dispose();

        Assert.Equal(count, stream.Writes.Count);
    }

    private static string Encoding_ASCII(byte[] bytes) => System.Text.Encoding.ASCII.GetString(bytes);
}
