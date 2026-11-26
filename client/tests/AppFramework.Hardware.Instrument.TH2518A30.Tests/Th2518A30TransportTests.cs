using System.Net;
using System.Net.Sockets;
using System.Text;
using AppFramework.Hardware.Instrument.TH2518A30;

namespace AppFramework.Hardware.Instrument.TH2518A30.Tests;

public sealed class Th2518A30TransportTests
{
    [Fact]
    public async Task QueryAsync_SendsCommandWithNewline_AndReturnsResponse_AfterEcho()
    {
        List<string> received = [];
        await using LoopbackServer server = new(async (stream, token) =>
        {
            using StreamReader reader = new(stream, Encoding.ASCII);
            using StreamWriter writer = new(stream, Encoding.ASCII) { NewLine = "\n" };
            string line = await reader.ReadLineAsync(token) ?? string.Empty;
            received.Add(line);
            await writer.WriteLineAsync(line);            // 回显
            await writer.WriteLineAsync("CH1,1.5,+01;");  // 响应
            await writer.FlushAsync();
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        await transport.OpenAsync(server.Options, CancellationToken.None);

        string response = await transport.QueryAsync("TRIG", TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Equal("CH1,1.5,+01;", response);
        Assert.Equal("TRIG", received.Single());
    }

    [Fact]
    public async Task QueryAsync_Timeout_ThrowsTimeoutException()
    {
        await using LoopbackServer server = new(async (stream, token) =>
        {
            using StreamReader reader = new(stream, Encoding.ASCII);
            await reader.ReadLineAsync(token);
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        await transport.OpenAsync(server.Options, CancellationToken.None);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            transport.QueryAsync("TRIG", TimeSpan.FromMilliseconds(200), CancellationToken.None));
    }

    [Fact]
    public async Task ActiveFrame_WithoutPendingQuery_RaisesDataReceived()
    {
        await using LoopbackServer server = new(async (stream, token) =>
        {
            using StreamWriter writer = new(stream, Encoding.ASCII) { NewLine = "\n" };
            await writer.WriteLineAsync("CH9,2.0,+01;");
            await writer.FlushAsync();
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.DataReceived += (_, e) => received.TrySetResult(e.Data);
        await transport.OpenAsync(server.Options, CancellationToken.None);

        Assert.Equal("CH9,2.0,+01;", await received.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_NoEchoResponseStartingWithCommand_IsNotTruncated()
    {
        await using LoopbackServer server = new(async (stream, token) =>
        {
            Assert.Equal("TRIG", await ReadCommandAsync(stream, token));
            await WriteLinesAsync(stream, token, "TRIGGER-RESPONSE");
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        await transport.OpenAsync(server.Options, CancellationToken.None);

        string response = await transport.QueryAsync("TRIG", TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Equal("TRIGGER-RESPONSE", response);
    }

    [Fact]
    public async Task SendAsync_WritesRawLineFeedWithoutCarriageReturn()
    {
        TaskCompletionSource<byte[]> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackServer server = new(async (stream, token) =>
        {
            received.TrySetResult(await ReadLineBytesAsync(stream, token));
            await WriteLinesAsync(stream, token, "OK");
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        await transport.OpenAsync(server.Options, CancellationToken.None);

        await transport.SendAsync("TRIG", CancellationToken.None);
        byte[] bytes = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(new byte[] { 0x54, 0x52, 0x49, 0x47, 0x0A }, bytes);
        Assert.Equal(0x0A, bytes[^1]);
        Assert.DoesNotContain((byte)0x0D, bytes);
    }

    [Fact]
    public async Task CloseAsync_WithPendingQuery_CompletesQueryWithoutHanging()
    {
        TaskCompletionSource commandReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackServer server = new(async (stream, token) =>
        {
            await ReadCommandAsync(stream, token);
            commandReceived.TrySetResult();
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        await transport.OpenAsync(server.Options, CancellationToken.None);
        Task<string> query = transport.QueryAsync("TRIG", TimeSpan.FromSeconds(10), CancellationToken.None);
        await commandReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await transport.CloseAsync().WaitAsync(TimeSpan.FromSeconds(2));

        AssertConnectionClosed(await Record.ExceptionAsync(() => query.WaitAsync(TimeSpan.FromSeconds(2))));
    }

    [Fact]
    public async Task QueryAsync_LateResponseAfterTimeout_RaisesDataReceived()
    {
        TaskCompletionSource releaseLateResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackServer server = new(async (stream, token) =>
        {
            await ReadCommandAsync(stream, token);
            await releaseLateResponse.Task.WaitAsync(token);
            await WriteLinesAsync(stream, token, "LATE-RESPONSE");
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        transport.DataReceived += (_, e) => received.TrySetResult(e.Data);
        await transport.OpenAsync(server.Options, CancellationToken.None);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            transport.QueryAsync("TRIG", TimeSpan.FromMilliseconds(200), CancellationToken.None));
        releaseLateResponse.TrySetResult();

        Assert.Equal("LATE-RESPONSE", await received.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task QueryAsync_RetryAfterTimeoutWithoutLateResponse_ReturnsSecondResponse()
    {
        await using LoopbackServer server = new(async (stream, token) =>
        {
            Assert.Equal("FIRST", await ReadCommandAsync(stream, token));
            Assert.Equal("SECOND", await ReadCommandAsync(stream, token));
            await WriteLinesAsync(stream, token, "SECOND-RESPONSE");
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        await transport.OpenAsync(server.Options, CancellationToken.None);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            transport.QueryAsync("FIRST", TimeSpan.FromMilliseconds(200), CancellationToken.None));
        string response = await transport.QueryAsync("SECOND", TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Equal("SECOND-RESPONSE", response);
    }

    [Fact]
    public async Task Dispose_FromDataReceived_DoesNotDeadlockReader()
    {
        TaskCompletionSource handlerReturned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackServer server = new(async (stream, token) =>
        {
            await WriteLinesAsync(stream, token, "UNSOLICITED");
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        transport.DataReceived += (_, _) =>
        {
            transport.Dispose();
            handlerReturned.TrySetResult();
        };
        await transport.OpenAsync(server.Options, CancellationToken.None);

        await handlerReturned.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task CloseAsync_ConcurrentWithQueuedOperations_CompletesAllWithoutStranding()
    {
        TaskCompletionSource commandReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackServer server = new(async (stream, token) =>
        {
            await ReadCommandAsync(stream, token);
            commandReceived.TrySetResult();
            await WaitForCancellationAsync(token);
        });
        using Th2518A30Transport transport = new();
        await transport.OpenAsync(server.Options, CancellationToken.None);
        Task<string> firstQuery = transport.QueryAsync("BLOCK", TimeSpan.FromSeconds(10), CancellationToken.None);
        await commandReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task[] operations =
        [
            firstQuery,
            transport.QueryAsync("QUEUED-QUERY", TimeSpan.FromSeconds(10), CancellationToken.None),
            transport.SendAsync("QUEUED-SEND", CancellationToken.None),
            transport.QueryAsync("QUEUED-QUERY-2", TimeSpan.FromSeconds(10), CancellationToken.None)
        ];

        Task firstClose = transport.CloseAsync();
        Task secondClose = transport.CloseAsync();
        transport.Dispose();
        await Task.WhenAll(firstClose, secondClose).WaitAsync(TimeSpan.FromSeconds(2));

        foreach (Task operation in operations)
        {
            AssertConnectionClosed(await Record.ExceptionAsync(() => operation.WaitAsync(TimeSpan.FromSeconds(2))));
        }
    }

    [Fact]
    public async Task ConnectAsync_CanceledHandshake_ClosesSocket()
    {
        TaskCompletionSource handshakeReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource socketClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackServer server = new(async (stream, token) =>
        {
            string command = await ReadCommandAsync(stream, token);
            if (command != "*IDN?")
            {
                throw new InvalidOperationException($"Unexpected handshake command: {command}");
            }
            handshakeReceived.TrySetResult();
            try
            {
                int read = await stream.ReadAsync(new byte[1], token);
                if (read == 0)
                {
                    socketClosed.TrySetResult();
                }
            }
            catch (IOException)
            {
                socketClosed.TrySetResult();
            }
            catch (ObjectDisposedException)
            {
                socketClosed.TrySetResult();
            }
        });
        using Th2518A30Device device = new("handshake-test", server.Options);
        using CancellationTokenSource cancellation = new();
        Task<bool> connect = device.ConnectAsync(cancellation.Token);
        await handshakeReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await cancellation.CancelAsync();

        Assert.False(await connect.WaitAsync(TimeSpan.FromSeconds(2)));
        await socketClosed.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private static void AssertConnectionClosed(Exception? exception)
    {
        Assert.True(
            exception is InvalidOperationException or OperationCanceledException,
            $"Expected InvalidOperationException or OperationCanceledException, got {exception}");
    }

    private static Task WaitForCancellationAsync(CancellationToken token)
        => Task.Delay(Timeout.Infinite, token);

    private static async Task<byte[]> ReadLineBytesAsync(NetworkStream stream, CancellationToken token)
    {
        List<byte> bytes = [];
        byte[] buffer = new byte[1];
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(), token);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }
            bytes.Add(buffer[0]);
            if (buffer[0] == 0x0A)
            {
                return bytes.ToArray();
            }
        }
    }

    private static async Task<string> ReadCommandAsync(NetworkStream stream, CancellationToken token)
        => Encoding.ASCII.GetString(await ReadLineBytesAsync(stream, token)).TrimEnd('\r', '\n');

    private static async Task WriteLinesAsync(NetworkStream stream, CancellationToken token, params string[] lines)
    {
        byte[] payload = Encoding.ASCII.GetBytes(string.Join("\n", lines) + "\n");
        await stream.WriteAsync(payload, token);
        await stream.FlushAsync(token);
    }

    private sealed class LoopbackServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Task _serve;
        private TcpClient? _accepted;

        public LoopbackServer(Func<NetworkStream, CancellationToken, Task> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _serve = ServeAsync(handler);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Th2518A30ConnectionOptions Options => new()
        {
            IpAddress = "127.0.0.1",
            TcpPort = Port,
            ConnectTimeoutMs = 2000,
            ResponseTimeoutMs = 1000
        };

        public async ValueTask DisposeAsync()
        {
            try
            {
                _lifetime.Cancel();
                _listener.Stop();
                Volatile.Read(ref _accepted)?.Dispose();
                await _serve.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // 测试收尾：服务端读取被取消/连接关闭属正常。
            }
            finally
            {
                _lifetime.Dispose();
            }
        }

        private async Task ServeAsync(Func<NetworkStream, CancellationToken, Task> handler)
        {
            using TcpClient accepted = await _listener.AcceptTcpClientAsync(_lifetime.Token);
            Volatile.Write(ref _accepted, accepted);
            await using NetworkStream stream = accepted.GetStream();
            await handler(stream, _lifetime.Token);
        }
    }
}
