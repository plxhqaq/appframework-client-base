using System.Text;
using AppFramework.Hardware.Instrument.TH2690;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

public sealed class Th2690TransportTests
{
    [Fact]
    public void Defaults_AreCom9600EightNoneOne_WithLfCandidateProtocol()
    {
        Th2690ConnectionOptions options = new();

        Assert.Equal(Th2690ConnectionMode.Com, options.Mode);
        Assert.Equal("COM1", options.PortName);
        Assert.Equal(9600, options.BaudRate);
        Assert.Equal(2000, options.CommandTimeoutMs);
        Assert.Equal(5000, options.ResponseTimeoutMs);
        Assert.Equal(5000, options.HandshakeTimeoutMs);
        options.Validate();
    }

    [Fact]
    public void Validate_ComChecksOnlyComFields_AndEnforcesBaudWhitelist()
    {
        Th2690ConnectionOptions valid = new()
        {
            Mode = Th2690ConnectionMode.Com,
            PortName = "COM10",
            BaudRate = 115200,
            Host = "not-an-ip",
            Port = 0
        };
        valid.Validate();

        Assert.Throws<ArgumentException>(() => new Th2690ConnectionOptions { PortName = "COM0" }.Validate());
        Assert.Throws<ArgumentException>(() => new Th2690ConnectionOptions { PortName = "COM" }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Th2690ConnectionOptions { BaudRate = 19200 }.Validate());
    }

    [Fact]
    public void Validate_LanChecksOnlyLanFields_AndRequiresIpAddressAndPortRange()
    {
        Th2690ConnectionOptions valid = new()
        {
            Mode = Th2690ConnectionMode.Lan,
            Host = "192.168.1.20",
            Port = 65535,
            PortName = "invalid-com-name",
            BaudRate = 123
        };
        valid.Validate();

        Assert.Throws<ArgumentException>(() => new Th2690ConnectionOptions
        {
            Mode = Th2690ConnectionMode.Lan,
            Host = "instrument.local"
        }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Th2690ConnectionOptions
        {
            Mode = Th2690ConnectionMode.Lan,
            Host = "192.168.1.20",
            Port = 0
        }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Th2690ConnectionOptions
        {
            Mode = Th2690ConnectionMode.Lan,
            Host = "192.168.1.20",
            Port = 65536
        }.Validate());
    }

    [Theory]
    [InlineData(99)]
    [InlineData(120001)]
    public void Validate_RejectsTimeoutsOutside100To120000(int timeout)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Th2690ConnectionOptions
        {
            CommandTimeoutMs = timeout
        }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Th2690ConnectionOptions
        {
            ResponseTimeoutMs = timeout
        }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Th2690ConnectionOptions
        {
            HandshakeTimeoutMs = timeout
        }.Validate());
    }

    [Fact]
    public async Task SendAsync_WritesLfOnly_AndEmitsRawTransmitTrace()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        Th2690TraceEventArgs? trace = null;
        transport.Trace += (_, e) => trace = e;

        await transport.SendAsync(Th2690Commands.Stop);

        byte[] payload = stream.Writes.Single();
        Assert.Equal("FUNC:STOP\n", Encoding.ASCII.GetString(payload));
        Assert.DoesNotContain((byte)'\r', payload);
        Assert.NotNull(trace);
        Assert.Equal(Th2690TraceDirection.Transmit, trace.Direction);
        Assert.Equal(payload, trace.Data);
    }

    [Fact]
    public async Task QueryAsync_FramesOnLf_AcrossReadChunks_WhenIdleGapTimeoutIsLong()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream, frameIdleTimeout: TimeSpan.FromSeconds(5));
        Task<string> query = transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromSeconds(2));

        stream.Enqueue("TH26");
        stream.Enqueue("90\r");
        Assert.False(query.IsCompleted);
        stream.Enqueue("\n");

        Assert.Equal("TH2690", await query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_NoNewlineResponse_DispatchesAfterIdleGap_AcrossSplitChunks()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream, frameIdleTimeout: TimeSpan.FromMilliseconds(300));
        Task<string> query = transport.QueryAsync("FUNC:SRC?", TimeSpan.FromSeconds(2));

        stream.Enqueue("O");
        await Task.Delay(20);
        stream.Enqueue("FF");

        Assert.Equal("OFF", await query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_NoNewlineResponse_IdentityWithoutLf_IsDelivered()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream, frameIdleTimeout: TimeSpan.FromMilliseconds(50));
        Task<string> query = transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromSeconds(2));

        stream.Enqueue("TH2690,V1.0.47,R08C230105");

        Assert.Equal("TH2690,V1.0.47,R08C230105", await query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_IgnoresEmptyLines_AndFiltersExactEcho_InStickyPacket()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        Task<string> query = transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromSeconds(2));

        stream.Enqueue("\n*IDN?\n\nTH2690,serial\n");

        Assert.Equal("TH2690,serial", await query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_ResponseTimeout_ClosesConnection_AndLateFrameCannotSatisfyNextQuery()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        TaskCompletionSource<IOException> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.ConnectionLost += (_, e) => lost.TrySetResult(e);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromMilliseconds(100)));

        Assert.IsAssignableFrom<IOException>(await lost.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(transport.IsOpen);
        stream.Enqueue("LATE-RESPONSE\n");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_CallerCancellation_CancelsPendingWait()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource<IOException> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.ConnectionLost += (_, e) => lost.TrySetResult(e);
        Task<string> query = transport.QueryAsync(
            Th2690Commands.IdentityQuery,
            TimeSpan.FromSeconds(10),
            cancellation.Token);
        await TestAsync.WaitUntilAsync(() => stream.Writes.Count == 1);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsAssignableFrom<IOException>(await lost.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(transport.IsOpen);
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(Th2690Commands.Stop));
    }

    [Fact]
    public async Task SendAsync_WriteTimeout_IsConfigurable()
    {
        FakeDuplexStream stream = new((_, token) => Task.Delay(Timeout.Infinite, token));
        using Th2690Transport transport = new(stream, TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAsync<TimeoutException>(() => transport.SendAsync(Th2690Commands.Stop));
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public async Task QueryAndSend_AreSerialized_UntilQueryResponseArrives()
    {
        TaskCompletionSource firstWriteEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirstWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondWriteEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeDuplexStream stream = new(async (bytes, token) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            if (command == "FIRST")
            {
                firstWriteEntered.TrySetResult();
                await releaseFirstWrite.Task.WaitAsync(token);
            }
            else if (command == "SECOND")
            {
                secondWriteEntered.TrySetResult();
            }
        });
        using Th2690Transport transport = new(stream);
        Task<string> first = transport.QueryAsync("FIRST", TimeSpan.FromSeconds(10));
        await firstWriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task second = transport.SendAsync("SECOND");
        releaseFirstWrite.TrySetResult();
        await TestAsync.WaitUntilAsync(() => stream.Writes.Count == 1);

        Assert.False(second.IsCompleted);
        Assert.False(secondWriteEntered.Task.IsCompleted);
        stream.Enqueue("FIRST-RESPONSE\n");

        Assert.Equal("FIRST-RESPONSE", await first.WaitAsync(TimeSpan.FromSeconds(5)));
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["FIRST", "SECOND"], stream.Commands);
    }

    [Fact]
    public async Task CloseAsync_CompletesPendingQuery_WithoutHanging()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        Task<string> query = transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromSeconds(10));
        await TestAsync.WaitUntilAsync(() => stream.Writes.Count == 1);

        await transport.CloseAsync().WaitAsync(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task ActiveFrame_RaisesDataReceived_AndRawReceiveTrace()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<byte> raw = [];
        object rawGate = new();
        transport.DataReceived += (_, e) => received.TrySetResult(e.Data);
        transport.Trace += (_, e) =>
        {
            if (e.Direction != Th2690TraceDirection.Receive)
            {
                return;
            }

            lock (rawGate)
            {
                raw.AddRange(e.Data);
            }
        };

        stream.Enqueue("UNSOLICITED\n");

        Assert.Equal("UNSOLICITED", await received.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        await TestAsync.WaitUntilAsync(() =>
        {
            lock (rawGate)
            {
                return raw.Count >= "UNSOLICITED\n".Length;
            }
        });
        lock (rawGate)
        {
            Assert.Equal("UNSOLICITED\n", Encoding.ASCII.GetString(raw.ToArray()));
        }
    }

    [Fact]
    public async Task StreamEof_RaisesConnectionLost_AndRejectsFurtherCommands()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        TaskCompletionSource<IOException> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.ConnectionLost += (_, e) => lost.TrySetResult(e);

        stream.CompleteReads();

        Assert.IsAssignableFrom<IOException>(await lost.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(transport.IsOpen);
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(Th2690Commands.Stop));
    }

    [Fact]
    public async Task Reattach_IsolatesOldGenerationPendingQueryAndLateFrames()
    {
        FakeDuplexStream oldStream = new();
        using Th2690Transport transport = new(oldStream);
        Task<string> oldQuery = transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromSeconds(10));
        await TestAsync.WaitUntilAsync(() => oldStream.Writes.Count == 1);

        FakeDuplexStream newStream = new();
        await transport.ReattachAsync(newStream);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => oldQuery.WaitAsync(TimeSpan.FromSeconds(2)));

        Task<string> newQuery = transport.QueryAsync(Th2690Commands.IdentityQuery, TimeSpan.FromSeconds(2));
        await TestAsync.WaitUntilAsync(() => newStream.Writes.Count == 1);
        oldStream.Enqueue("OLD-GENERATION\n");
        newStream.Enqueue("TH2690,new\n");

        Assert.Equal("TH2690,new", await newQuery.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task OversizeFrame_IsRejected_AndConnectionIsFaulted()
    {
        FakeDuplexStream stream = new();
        using Th2690Transport transport = new(stream);
        TaskCompletionSource<IOException> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.ConnectionLost += (_, e) => lost.TrySetResult(e);

        stream.Enqueue(new string('x', Th2690Transport.MaximumFrameLength + 1));

        Assert.IsAssignableFrom<IOException>(await lost.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(transport.IsOpen);
    }
}
