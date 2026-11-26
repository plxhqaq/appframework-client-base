using System.IO.Ports;
using System.Text;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument.Keithley2602;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

public sealed class Keithley2602TransportTests
{
    [Fact]
    public async Task SendAsync_WritesCrLf_AndEmitsRawTransmitTrace()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        SerialTraceEventArgs? trace = null;
        transport.Trace += (_, e) => trace = e;

        await transport.SendAsync("smua.source.output=smua.OUTPUT_OFF");

        Assert.Equal("smua.source.output=smua.OUTPUT_OFF\r\n", Encoding.ASCII.GetString(stream.Writes.Single()));
        Assert.NotNull(trace);
        Assert.Equal(SerialTraceDirection.Transmit, trace.Direction);
        Assert.Equal([0x0D, 0x0A], trace.Data.TakeLast(2));
    }

    [Fact]
    public async Task QueryAsync_FramesOnFirstCrOrLf_AcrossReadChunks()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        Task<string> query = transport.QueryAsync("*IDN?", TimeSpan.FromSeconds(2));

        stream.Enqueue("Keith");
        stream.Enqueue("ley\r");
        Assert.False(query.IsCompleted);
        stream.Enqueue("\n");

        Assert.Equal("Keithley", await query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_IgnoresExactCommandEcho_ButKeepsRealResponse()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        Task<string> query = transport.QueryAsync("*IDN?", TimeSpan.FromSeconds(2));

        stream.Enqueue("*IDN?\r\nKeithley Instruments\r\n");

        Assert.Equal("Keithley Instruments", await query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_ResponseTimeout_ThrowsTimeoutException()
    {
        using Keithley2602Transport transport = new(new FakeDuplexStream());

        await Assert.ThrowsAsync<TimeoutException>(() =>
            transport.QueryAsync("*IDN?", TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task QueryAsync_CallerCancellation_CancelsPendingWait()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        using CancellationTokenSource cancellation = new();
        Task<string> query = transport.QueryAsync("*IDN?", TimeSpan.FromSeconds(10), cancellation.Token);
        await TestAsync.WaitUntilAsync(() => stream.Writes.Count == 1);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task SendAsync_WriteTimeout_IsConfigurable()
    {
        FakeDuplexStream stream = new((_, token) => Task.Delay(Timeout.Infinite, token));
        using Keithley2602Transport transport = new(stream, TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAsync<TimeoutException>(() => transport.SendAsync("BLOCKED"));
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
        using Keithley2602Transport transport = new(stream);
        Task<string> first = transport.QueryAsync("FIRST", TimeSpan.FromSeconds(2));
        await firstWriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task second = transport.SendAsync("SECOND");
        releaseFirstWrite.TrySetResult();
        await TestAsync.WaitUntilAsync(() => stream.Writes.Count == 1);

        Assert.False(second.IsCompleted);
        Assert.False(secondWriteEntered.Task.IsCompleted);
        stream.Enqueue("FIRST-RESPONSE\r\n");

        Assert.Equal("FIRST-RESPONSE", await first.WaitAsync(TimeSpan.FromSeconds(2)));
        await second.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(["FIRST", "SECOND"], stream.Commands);
    }

    [Fact]
    public async Task CloseAsync_CompletesPendingQuery_WithoutHanging()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        Task<string> query = transport.QueryAsync("*IDN?", TimeSpan.FromSeconds(10));
        await TestAsync.WaitUntilAsync(() => stream.Writes.Count == 1);

        await transport.CloseAsync().WaitAsync(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task ActiveFrame_RaisesDataReceived_AndRawReceiveTrace()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<byte> raw = [];
        object rawGate = new();
        transport.DataReceived += (_, e) => received.TrySetResult(e.Data);
        transport.Trace += (_, e) =>
        {
            if (e.Direction != SerialTraceDirection.Receive) return;
            lock (rawGate) raw.AddRange(e.Data);
        };

        stream.Enqueue("UNSOLICITED\r\n");

        Assert.Equal("UNSOLICITED", await received.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        await TestAsync.WaitUntilAsync(() =>
        {
            lock (rawGate) return raw.Count >= "UNSOLICITED\r\n".Length;
        });
        lock (rawGate)
        {
            Assert.Equal("UNSOLICITED\r\n", Encoding.ASCII.GetString(raw.ToArray()));
        }
    }

    [Fact]
    public async Task StreamEof_RaisesConnectionLost_AndRejectsFurtherCommands()
    {
        FakeDuplexStream stream = new();
        using Keithley2602Transport transport = new(stream);
        TaskCompletionSource<IOException> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.ConnectionLost += (_, e) => lost.TrySetResult(e);

        stream.CompleteReads();

        Assert.IsAssignableFrom<IOException>(await lost.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(transport.IsOpen);
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync("*IDN?"));
    }

    [Fact]
    public void Defaults_Are9600EightNoneOne_WithConfigurableTimeouts()
    {
        Keithley2602ConnectionOptions options = new();

        Assert.Equal(9600, options.BaudRate);
        Assert.Equal(8, options.DataBits);
        Assert.Equal(Parity.None, options.Parity);
        Assert.Equal(StopBits.One, options.StopBits);
        Assert.Equal(Handshake.None, options.Handshake);
        Assert.True(options.CommandTimeoutMs > 0);
        Assert.True(options.ResponseTimeoutMs > 0);
        Assert.True(options.HandshakeTimeoutMs > 0);
    }
}
