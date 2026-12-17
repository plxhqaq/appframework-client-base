using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument.LcrSerial;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

public sealed class LcrSerialTests
{
    [Fact]
    public async Task Connect_OnlyHandshakes_ThenProfileCommandsPassThroughUnchanged()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding_ASCII(bytes).TrimEnd('\r', '\n');
            if (command == "*IDN?") stream.Enqueue("Generic,LCR,Serial\r\n");
            else if (command == "PROFILE:SETUP?") stream.Enqueue("PROFILE-SETUP-VALUE\r\n");
            return Task.CompletedTask;
        });
        using LcrSerialTransport transport = new(stream);
        using LcrSerialDevice device = new("lcr", new LcrSerialConnectionOptions(), transport);

        Assert.True(await device.ConnectAsync());
        string response = await device.QueryAsync("PROFILE:SETUP?");

        Assert.Equal("PROFILE-SETUP-VALUE", response);
        Assert.Equal(["*IDN?", "PROFILE:SETUP?"], stream.Commands);
        Assert.Equal("*IDN?\r\n", Encoding_ASCII(stream.Writes[0]));
    }

    [Fact]
    public async Task QueryAsync_UsesCrLfFraming_AndSupportsLoneLf()
    {
        FakeDuplexStream stream = new();
        using LcrSerialTransport transport = new(stream);
        Task<string> query = transport.QueryAsync("*IDN?", TimeSpan.FromSeconds(2));

        stream.Enqueue("Generic");
        stream.Enqueue("-LCR\n");

        Assert.Equal("Generic-LCR", await query.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("*IDN?\r\n", Encoding_ASCII(stream.Writes.Single()));
    }

    [Fact]
    public async Task QueryAsync_TimeoutAndCancellation_DoNotRequirePhysicalPort()
    {
        using LcrSerialTransport transport = new(new FakeDuplexStream());
        await Assert.ThrowsAsync<TimeoutException>(() =>
            transport.QueryAsync("*IDN?", TimeSpan.FromMilliseconds(100)));

        using CancellationTokenSource cancellation = new();
        Task<string> query = transport.QueryAsync("*IDN?", TimeSpan.FromSeconds(10), cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task RuntimeDisconnect_EntersFaultState()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            if (Encoding_ASCII(bytes).TrimEnd('\r', '\n') == "*IDN?")
                stream.Enqueue("Generic,LCR\r\n");
            return Task.CompletedTask;
        });
        using LcrSerialTransport transport = new(stream);
        using LcrSerialDevice device = new("lcr", new LcrSerialConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        stream.CompleteReads();
        await TestAsync.WaitUntilAsync(() => device.State == HardwareConnectionState.Error);

        Assert.Equal(HardwareConnectionState.Error, device.State);
    }

    [Fact]
    public async Task NoResponseMarksOffline_ThenAnyReceivedContentRestoresConnected_WithoutHeartbeatProbe()
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            if (Encoding_ASCII(bytes).TrimEnd('\r', '\n') == "*IDN?")
                stream.Enqueue("Generic,LCR\r\n");
            return Task.CompletedTask;
        });
        using LcrSerialTransport transport = new(stream);
        using LcrSerialDevice device = new("lcr", new LcrSerialConnectionOptions { ResponseTimeoutMs = 100 }, transport);
        Assert.True(await device.ConnectAsync());
        Assert.Equal(HeartbeatProbeMode.None, device.ProbeMode);

        await Assert.ThrowsAsync<TimeoutException>(() => device.QueryAsync("NO-RESPONSE?"));
        Assert.Equal(HardwareConnectionState.Error, device.State);

        int writes = stream.Writes.Count;
        Assert.True(await device.ProbeAliveAsync());
        Assert.Equal(writes, stream.Writes.Count);

        stream.Enqueue("UNPARSABLE-RAW\r\n");
        await TestAsync.WaitUntilAsync(() => device.State == HardwareConnectionState.Connected);
        Assert.Equal(HardwareConnectionState.Connected, device.State);
    }

    [Fact]
    public void DefaultsAndDescriptor_AreGenericSerial_WithNoModelSpecificSetup()
    {
        LcrSerialConnectionOptions options = new();
        Assert.Equal(9600, options.BaudRate);
        Assert.Equal(8, options.DataBits);
        Assert.Equal(Parity.None, options.Parity);
        Assert.Equal(StopBits.One, options.StopBits);
        Assert.Equal(Handshake.None, options.Handshake);
        Assert.Equal(3000, options.ResponseTimeoutMs);
        Assert.Equal(HardwareDeviceTypes.LcrSerial, LcrSerialPlugin.Instance.TypeId);
        Assert.Equal("HSW_PluginLcrSerial", LcrSerialPlugin.Instance.DisplayNameKey);
        Assert.Equal(
            ["PortName", "BaudRate", "DataBits", "StopBits", "Parity", "FlowControl",
                "CommandTimeoutMs", "ResponseTimeoutMs", "HandshakeTimeoutMs",
                "CommandSet", "CommandDelimiter", "CommandCase"],
            LcrSerialPlugin.Instance.ConnectionProperties.Select(static property => property.Key));
        Assert.DoesNotContain(LcrSerialPlugin.Instance.ConnectionProperties,
            static property => property.Key.Contains("Model", StringComparison.OrdinalIgnoreCase)
                || property.Key.EndsWith("SetupCommand", StringComparison.OrdinalIgnoreCase)
                || property.Key.EndsWith("QueryCommand", StringComparison.OrdinalIgnoreCase));
    }

    private static string Encoding_ASCII(byte[] bytes) => System.Text.Encoding.ASCII.GetString(bytes);
}
