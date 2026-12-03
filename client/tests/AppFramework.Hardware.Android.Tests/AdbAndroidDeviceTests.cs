using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android.Tests;

public sealed class AdbAndroidDeviceTests
{
    private const string Serial = "SERIAL-1";
    private const string OnlineListing = "List of devices attached\nSERIAL-1\tdevice product:board model:test\n";

    [Theory]
    [InlineData("List of devices attached\nOTHER\tdevice product:first\nserial-1\tdevice product:target\n", true)]
    [InlineData("List of devices attached\nOTHER\tdevice product:first\n", false)]
    [InlineData("List of devices attached\nSERIAL-1\tunauthorized\n", false)]
    [InlineData("List of devices attached\nSERIAL-1\toffline\n", false)]
    [InlineData("List of devices attached\nSERIAL-10\tdevice product:not-exact\n", false)]
    public async Task Connect_RequiresExplicitCaseInsensitiveSerialWithDeviceState(string listing, bool expected)
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(listing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);

        bool connected = await device.ConnectAsync();

        Assert.Equal(expected, connected);
        Assert.Equal(expected ? HardwareConnectionState.Connected : HardwareConnectionState.Error, device.State);
        AdbTransportCall call = Assert.Single(transport.Calls);
        Assert.Equal(["devices", "-l"], call.Arguments);
    }

    [Fact]
    public async Task ExecuteAdbAsync_UsesUnified800msFloor_AndAlwaysAddsExplicitSerial()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());

        Task<string> command = device.ExecuteAdbAsync(["shell", "complete payload with spaces"], AndroidCommandKind.Read);
        Assert.False(command.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(799));
        Assert.Single(transport.Calls);
        clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal("OK", await command.WaitAsync(TimeSpan.FromSeconds(1)));
        AdbTransportCall[] calls = transport.Calls.ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Equal(["-s", Serial, "shell", "complete payload with spaces"], calls[1].Arguments);
        Assert.Equal(TimeSpan.FromMilliseconds(5000), calls[1].Timeout);
        Assert.Equal(TimeSpan.FromMilliseconds(800), clock.GetElapsedTime(calls[0].StartedAtTimestamp, calls[1].StartedAtTimestamp));
    }

    [Fact]
    public async Task ExecuteAdbAsync_SpecialUses1000msFromPreviousActualStart()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());

        Task<string> read = device.ExecuteAdbAsync(["read"], AndroidCommandKind.Read);
        clock.Advance(TimeSpan.FromMilliseconds(800));
        await read.WaitAsync(TimeSpan.FromSeconds(1));

        Task<string> special = device.ExecuteAdbAsync(["special"], AndroidCommandKind.Special);
        clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal(2, transport.Calls.Count);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await special.WaitAsync(TimeSpan.FromSeconds(1));

        AdbTransportCall[] calls = transport.Calls.ToArray();
        Assert.Equal(3, calls.Length);
        Assert.Equal(TimeSpan.FromMilliseconds(800), clock.GetElapsedTime(calls[0].StartedAtTimestamp, calls[1].StartedAtTimestamp));
        Assert.Equal(TimeSpan.FromMilliseconds(1000), clock.GetElapsedTime(calls[1].StartedAtTimestamp, calls[2].StartedAtTimestamp));
    }

    [Fact]
    public async Task ExecuteAdbAsync_EnforcesIntervalFromPreviousFeedbackNotPreviousStart()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());

        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Handler = async (arguments, _, token) =>
        {
            if (arguments[^1] == "FIRST")
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return new AdbCommandResult(0, "OK", string.Empty);
        };

        Task<string> first = device.ExecuteAdbAsync(["FIRST"], AndroidCommandKind.Write);
        clock.Advance(TimeSpan.FromMilliseconds(800));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        // 第一条指令执行了 5 秒才返回：间隔从返回时刻起算，而不是从启动时刻。
        clock.Advance(TimeSpan.FromSeconds(5));
        release.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(1));

        Task<string> second = device.ExecuteAdbAsync(["SECOND"], AndroidCommandKind.Write);
        clock.Advance(TimeSpan.FromMilliseconds(799));
        Assert.Equal(2, transport.Calls.Count);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await second.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(3, transport.Calls.Count);
    }

    [Fact]
    public async Task ExecuteAdbAsync_DefaultIntervalCanRaiseBothReadAndWriteFloors()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        AdbConnectionOptions options = new()
        {
            SerialNumber = Serial,
            DefaultIntervalMs = 1200,
            ReadIntervalMs = 500,
            WriteIntervalMs = 800,
            SpecialIntervalMs = 1000
        };
        using AdbAndroidDevice device = CreateDevice(transport, clock, options);
        Assert.True(await device.ConnectAsync());

        Task<string> write = device.ExecuteAdbAsync(["write"], AndroidCommandKind.Write);
        clock.Advance(TimeSpan.FromMilliseconds(1200));
        await write.WaitAsync(TimeSpan.FromSeconds(1));
        Task<string> read = device.ExecuteAdbAsync(["read"], AndroidCommandKind.Read);
        clock.Advance(TimeSpan.FromMilliseconds(1200));
        await read.WaitAsync(TimeSpan.FromSeconds(1));

        AdbTransportCall[] calls = transport.Calls.ToArray();
        Assert.Equal(TimeSpan.FromMilliseconds(1200), clock.GetElapsedTime(calls[0].StartedAtTimestamp, calls[1].StartedAtTimestamp));
        Assert.Equal(TimeSpan.FromMilliseconds(1200), clock.GetElapsedTime(calls[1].StartedAtTimestamp, calls[2].StartedAtTimestamp));
    }

    [Fact]
    public async Task ExecuteAdbAsync_SerializesTransportCallsUntilPreviousCommandFinishes()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());

        TaskCompletionSource firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Handler = async (arguments, _, token) =>
        {
            if (arguments[^1] == "FIRST")
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task.WaitAsync(token);
            }
            return new AdbCommandResult(0, "OK", string.Empty);
        };

        Task<string> first = device.ExecuteAdbAsync(["FIRST"], AndroidCommandKind.Read);
        clock.Advance(TimeSpan.FromMilliseconds(800));
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Task<string> second = device.ExecuteAdbAsync(["SECOND"], AndroidCommandKind.Read);
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.False(second.IsCompleted);
        Assert.Equal(2, transport.Calls.Count);
        releaseFirst.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(1));
        // 第二条命令要等第一条反馈后再经过最小间隔。
        clock.Advance(TimeSpan.FromMilliseconds(800));
        await second.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(["FIRST", "SECOND"], transport.Calls.Skip(1).Select(static call => call.Arguments[^1]));
        Assert.Equal(1, transport.MaxActive);
    }

    [Fact]
    public async Task ExecuteAdbAsync_FeedbackTimeoutWarnsWithoutEnteringErrorState()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        AdbConnectionOptions options = new() { SerialNumber = Serial, CommandTimeoutMs = 1234 };
        using AdbAndroidDevice device = CreateDevice(transport, clock, options);
        Assert.True(await device.ConnectAsync());
        transport.Handler = (_, _, _) => Task.FromException<AdbCommandResult>(new TimeoutException("fake timeout"));

        Task<string> command = device.ExecuteAdbAsync(["slow"], AndroidCommandKind.Read);
        clock.Advance(TimeSpan.FromMilliseconds(800));

        await Assert.ThrowsAsync<TimeoutException>(() => command);
        // 反馈超时不再判为通信故障：上层按“已收到反馈”继续，后续指令仍可执行。
        Assert.Equal(HardwareConnectionState.Connected, device.State);
        Assert.Equal(TimeSpan.FromMilliseconds(1234), transport.Calls[^1].Timeout);
        Assert.Contains(device.LogEntries, entry => entry.Level == HardwareLogLevel.Warn && entry.Message.Contains("fake timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAdbAsync_GateWaitIsBoundedByCommandTimeout()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        AdbConnectionOptions options = new() { SerialNumber = Serial, CommandTimeoutMs = 1000 };
        using AdbAndroidDevice device = CreateDevice(transport, clock, options);
        Assert.True(await device.ConnectAsync());

        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource blockedCts = new();
        transport.Handler = async (arguments, _, token) =>
        {
            if (arguments[^1] == "BLOCK")
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            return new AdbCommandResult(0, "OK", string.Empty);
        };

        Task<string> blocked = device.ExecuteAdbAsync(["BLOCK"], AndroidCommandKind.Read, blockedCts.Token);
        clock.Advance(TimeSpan.FromMilliseconds(800));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(1));

        // 上一条命令滞留占用命令闸：等待闸也必须有界（反馈超时 + 安全余量），否则整轮测试会永远挂住。
        Task<string> queued = device.ExecuteAdbAsync(["QUEUED"], AndroidCommandKind.Read);
        clock.Advance(TimeSpan.FromMilliseconds(10999));
        Assert.False(queued.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAsync<TimeoutException>(() => queued);
        Assert.Equal(HardwareConnectionState.Connected, device.State);

        await blockedCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked);
    }

    [Fact]
    public async Task ExecuteAdbAsync_CallerCancellationKillsWaitWithoutMarkingCommunicationError()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Handler = async (_, _, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new AdbCommandResult(0, "unreachable", string.Empty);
        };
        using CancellationTokenSource cancellation = new();

        Task<string> command = device.ExecuteAdbAsync(["blocked"], AndroidCommandKind.Read, cancellation.Token);
        clock.Advance(TimeSpan.FromMilliseconds(800));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.Equal(HardwareConnectionState.Connected, device.State);
        Assert.Contains(device.LogEntries, entry => entry.Level == HardwareLogLevel.Warn && entry.Message.Contains("调用方取消", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAdbAsync_NonzeroExitEntersErrorAndThrowsAdbCommandException()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());
        transport.Handler = (_, _, _) => Task.FromResult(new AdbCommandResult(7, string.Empty, "device rejected command"));

        Task<string> command = device.ExecuteAdbAsync(["write"], AndroidCommandKind.Write);
        clock.Advance(TimeSpan.FromMilliseconds(800));

        AdbCommandException error = await Assert.ThrowsAsync<AdbCommandException>(() => command);
        Assert.Equal(7, error.ExitCode);
        Assert.Equal(HardwareConnectionState.Error, device.State);
    }

    [Fact]
    public async Task ActiveProbe_UsesDevicesListWithoutSerialFlag_AndDetectsOfflineDevice()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());
        Assert.Equal(HeartbeatProbeMode.ActiveProbe, device.ProbeMode);

        clock.Advance(TimeSpan.FromMilliseconds(800));
        Assert.True(await device.IsAvailableAsync());
        Assert.NotNull(device.LastHeartbeatOkAt);

        transport.DevicesOutput = "List of devices attached\nSERIAL-1\toffline\n";
        clock.Advance(TimeSpan.FromMilliseconds(800));
        Assert.False(await device.ProbeAliveAsync());
        Assert.All(transport.Calls, call => Assert.Equal(["devices", "-l"], call.Arguments));
    }

    [Fact]
    public async Task DisconnectAndDispose_AreIdempotent()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());

        await device.DisconnectAsync();
        await device.DisconnectAsync();
        Assert.Equal(HardwareConnectionState.Disconnected, device.State);
        Assert.False(await device.IsAvailableAsync());
        device.Dispose();
        device.Dispose();

        Assert.Equal(1, transport.DisposeCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            device.ExecuteAdbAsync(["shell", "true"], AndroidCommandKind.Read));
    }

    [Fact]
    public async Task ExecuteAdbAsync_RejectsEmptyPayloadAndUndefinedKindBeforeTransport()
    {
        ManualTimeProvider clock = new();
        FakeAdbCommandTransport transport = new(OnlineListing, clock.GetTimestamp);
        using AdbAndroidDevice device = CreateDevice(transport, clock);
        Assert.True(await device.ConnectAsync());

        await Assert.ThrowsAsync<ArgumentException>(() => device.ExecuteAdbAsync([], AndroidCommandKind.Read));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => device.ExecuteAdbAsync(["command"], (AndroidCommandKind)999));
        Assert.Single(transport.Calls);
    }

    private static AdbAndroidDevice CreateDevice(
        FakeAdbCommandTransport transport,
        ManualTimeProvider clock,
        AdbConnectionOptions? options = null)
    {
        return new AdbAndroidDevice("android", options ?? new AdbConnectionOptions { SerialNumber = Serial }, transport, clock);
    }
}
