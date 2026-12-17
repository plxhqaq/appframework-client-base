using System.Text;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument.TH2690;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

public sealed class Th2690DeviceTests
{
    [Fact]
    public async Task Connect_HandshakesThenRunsControlledSafetyStop_WithoutSettingSources()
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

        Assert.Equal(
            ["*IDN?", "FUNC:STOP", "FUNC:SRC OFF", "FUNC:AMMET OFF"],
            stream.Commands);
        Assert.All(stream.Writes, bytes => Assert.Equal((byte)'\n', bytes[^1]));
        Assert.All(stream.Writes, bytes => Assert.DoesNotContain((byte)'\r', bytes));
        Assert.DoesNotContain(stream.Commands, static command => command.Contains("VOLT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(stream.Commands, static command => command.Contains("CURR", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(stream.Commands, static command => command.Contains("RST", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(stream.Commands, static command => command.Contains("FACT", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(device.LastIdentity);
        Assert.Equal("SN123", device.LastIdentity.SerialNumber);
        Assert.Contains(device.LogEntries, static entry => entry.Message.Contains("[TX]", StringComparison.Ordinal));
        Assert.Contains(device.LogEntries, static entry => entry.Message.Contains("[RX]", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ACME,TH2690A,SN123,FW1.0")]
    [InlineData("ACME,TH2691,SN123,FW1.0")]
    [InlineData("ACME,Unknown,SN123,FW1.0")]
    public async Task Connect_RejectsNonExactModel_AndBestEffortStopsBeforeClose(string identity)
    {
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            if (Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n') == Th2690Commands.IdentityQuery)
            {
                stream.Enqueue(identity + "\n");
            }

            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);

        Assert.False(await device.ConnectAsync());

        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.False(transport.IsOpen);
        Assert.Equal(
            ["*IDN?", "FUNC:STOP", "FUNC:SRC OFF", "FUNC:AMMET OFF"],
            stream.Commands);
    }

    [Fact]
    public async Task Connect_HandshakeTimeout_ClosesWithoutFurtherWrites()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions
        {
            HandshakeTimeoutMs = 100
        }, transport);

        Assert.False(await device.ConnectAsync());

        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.False(transport.IsOpen);
        Assert.Equal([Th2690Commands.IdentityQuery], stream.Commands);
    }

    [Fact]
    public async Task RuntimeQueryTimeout_EntersFaultStateAndClosesTransport()
    {
        FakeDuplexStream stream = null!;
        int identityQueries = 0;
        stream = new((bytes, _) =>
        {
            if (Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n') == Th2690Commands.IdentityQuery
                && Interlocked.Increment(ref identityQueries) == 1)
            {
                stream.Enqueue("ACME,TH2690,SN123,FW1.0\n");
            }

            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions
        {
            ResponseTimeoutMs = 100
        }, transport);
        Assert.True(await device.ConnectAsync());

        await Assert.ThrowsAsync<TimeoutException>(() => device.QueryIdentityAsync());
        await TestAsync.WaitUntilAsync(() => !transport.CanAttemptSafetyWrite);

        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public async Task Disconnect_AttemptsSafetyStopAgain_BeforeClosing()
    {
        FakeDuplexStream stream = CreateIdentityResponder();
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        await device.DisconnectAsync();

        Assert.Equal(
            ["*IDN?", "FUNC:STOP", "FUNC:SRC OFF", "FUNC:AMMET OFF",
                "FUNC:STOP", "FUNC:SRC OFF", "FUNC:AMMET OFF"],
            stream.Commands);
        Assert.Equal(HardwareConnectionState.Disconnected, device.State);
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public async Task Disconnect_SafetyCommandFailure_PreservesFaultStateAndClosesTransport()
    {
        int sourceOffWrites = 0;
        FakeDuplexStream stream = null!;
        stream = new((bytes, _) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            if (command == Th2690Commands.IdentityQuery)
            {
                stream.Enqueue("ACME,TH2690,SN123,FW1.0\n");
            }
            else if (command == Th2690Commands.SourceOff && Interlocked.Increment(ref sourceOffWrites) == 2)
            {
                throw new IOException("Simulated source-off write failure.");
            }
            return Task.CompletedTask;
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        await device.DisconnectAsync();

        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.False(transport.IsOpen);
        Assert.Contains(device.LogEntries, static entry => entry.Level == HardwareLogLevel.Error);
    }

    [Fact]
    public async Task Device_RejectsFreeOrUnsafeCommands_BeforeWriting()
    {
        FakeDuplexStream stream = CreateIdentityResponder();
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());
        int count = stream.Writes.Count;

        await Assert.ThrowsAsync<ArgumentException>(() => device.QueryAsync("*RST"));
        await Assert.ThrowsAsync<ArgumentException>(() => device.QueryAsync("MEAS:RES?"));
        await Assert.ThrowsAsync<ArgumentException>(() => device.SendAsync("VOLT 100"));
        await Assert.ThrowsAsync<ArgumentException>(() => device.SendAsync("FUNC:SRC ON"));

        Assert.Equal(count, stream.Writes.Count);
    }

    [Fact]
    public async Task RuntimeDisconnect_EntersFaultState_AndAttemptsSafetyStop()
    {
        FakeDuplexStream stream = CreateIdentityResponder();
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        stream.CompleteReads();
        await TestAsync.WaitUntilAsync(() => device.State == HardwareConnectionState.Error);
        await TestAsync.WaitUntilAsync(() => stream.Writes.Count >= 7);

        Assert.Equal(HardwareConnectionState.Error, device.State);
        Assert.Contains(device.LogEntries, static entry => entry.Level == HardwareLogLevel.Error);
        Assert.Equal(
            ["FUNC:STOP", "FUNC:SRC OFF", "FUNC:AMMET OFF"],
            stream.Commands.Skip(4).Take(3));
        Assert.False(transport.CanAttemptSafetyWrite);
    }

    [Fact]
    public async Task HeartbeatDisabled_ProbeNeverSendsCommand_BeforeOrAfterLease()
    {
        FakeDuplexStream stream = CreateIdentityResponder();
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());
        int count = stream.Writes.Count;
        Assert.Equal(HeartbeatProbeMode.None, device.ProbeMode);

        IDisposable lease = device.SuppressHeartbeat();
        Assert.True(await device.ProbeAliveAsync());
        lease.Dispose();
        lease.Dispose();

        Assert.Equal(count, stream.Writes.Count);
        Assert.True(await device.ProbeAliveAsync());
        Assert.Equal(count, stream.Writes.Count);
    }

    [Fact]
    public async Task Dispose_AttemptsSafetyStop_WithIndependentFiniteToken()
    {
        FakeDuplexStream stream = CreateIdentityResponder();
        Th2690Transport transport = new(stream);
        Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        Assert.True(await device.ConnectAsync());

        device.Dispose();

        Assert.Equal(
            ["*IDN?", "FUNC:STOP", "FUNC:SRC OFF", "FUNC:AMMET OFF",
                "FUNC:STOP", "FUNC:SRC OFF", "FUNC:AMMET OFF"],
            stream.Commands);
        Assert.False(transport.IsOpen);
        transport.Dispose();
    }

    [Fact]
    public void LanOptions_RequireExplicitHostAndPort()
    {
        Th2690ConnectionOptions missing = new() { Mode = Th2690ConnectionMode.Lan };
        Assert.Throws<ArgumentException>(missing.Validate);

        Th2690ConnectionOptions configured = new()
        {
            Mode = Th2690ConnectionMode.Lan,
            Host = "192.0.2.10",
            Port = 45454
        };
        configured.Validate();
    }

    [Theory]
    [InlineData("ACME,TH2690,SN123,FW1.0", true)]
    [InlineData("TH2690", true)]
    [InlineData("ACME,TH2690A,SN123,FW1.0", false)]
    [InlineData("ACME,TH2691,SN123,FW1.0", false)]
    [InlineData("ACME,TH26901,SN123,FW1.0", false)]
    [InlineData("ACME,Unknown,SN123,FW1.0", false)]
    [InlineData("", false)]
    public void IdentityParser_AcceptsOnlyExplicitTh2690(string text, bool expected)
    {
        Assert.Equal(expected, Th2690Identity.TryParse(text, out Th2690Identity? identity));
        Assert.Equal(expected, identity is not null);
    }

    private static FakeDuplexStream CreateIdentityResponder()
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
        return stream;
    }
}
