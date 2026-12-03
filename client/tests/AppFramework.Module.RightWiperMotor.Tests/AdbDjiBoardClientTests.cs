using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Module.RightWiperMotor.Hardware;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class AdbDjiBoardClientTests
{
    [Fact]
    public async Task ReadWriteAsync_SerializesOverlappingCommands()
    {
        SerialRecordingAndroidDevice device = new();
        AdbDjiBoardClient client = new(device);

        await Task.WhenAll(
            client.WriteInt32Async(AdbDjiRegister.RotationalVoltageControl, 1),
            client.WriteInt32Async(AdbDjiRegister.RotationalVoltageControl, 2),
            client.ReadInt32Async(AdbDjiRegister.RotatingMotorCurrent));

        // 板卡命令必须等上一条返回结果后再发下一条，不允许重叠执行。
        Assert.Equal(1, device.MaxConcurrency);
        Assert.Equal(3, device.Commands);
    }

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

    [Fact]
    public async Task ReadWriteAsync_GateWaitTimeoutWarnsAndReturnsZero()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SerialRecordingAndroidDevice device = new();
        device.Handler = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return "Resp message, len = 9, data:\r\n  00 a0 c8 c4 8d 4c 1d 00 00 ";
        };
        AdbDjiBoardClient client = new(device, TimeSpan.FromMilliseconds(100));

        Task<int> first = client.ReadInt32Async(AdbDjiRegister.RotatingMotorCurrent);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(1));

        // 上一条板卡命令滞留未释放闸：排队超时按“已收到反馈”继续，返回默认值且不卡死。
        int skipped = await client.ReadInt32Async(AdbDjiRegister.PotentiometerVoltage);

        Assert.Equal(0, skipped);
        Assert.Equal(1, device.Commands);

        release.TrySetResult();
        Assert.Equal(7500, await first);
    }

    [Fact]
    public async Task ReadWriteAsync_FeedbackTimeoutReturnsDefaultAndChannelStaysUsable()
    {
        SerialRecordingAndroidDevice device = new()
        {
            Handler = _ => Task.FromException<string>(new TimeoutException("board timeout")),
        };
        AdbDjiBoardClient client = new(device);

        int timedOut = await client.ReadInt32Async(AdbDjiRegister.PotentiometerVoltage);

        // 反馈超时按“已收到反馈”继续，返回默认值且不抛异常。
        Assert.Equal(0, timedOut);
        Assert.Equal(1, device.Commands);

        // 后续指令不被超时拖住，仍能正常收发。
        device.Handler = null;
        Assert.Equal(7500, await client.ReadInt32Async(AdbDjiRegister.RotatingMotorCurrent));
        Assert.Equal(2, device.Commands);
    }

    [Fact]
    public async Task ReadWriteAsync_UnparsedFeedbackReturnsDefaultInsteadOfThrowing()
    {
        SerialRecordingAndroidDevice device = new()
        {
            Handler = _ => Task.FromResult("error: device offline"),
        };
        AdbDjiBoardClient client = new(device);

        int result = await client.ReadInt32Async(AdbDjiRegister.RotatingMotorCurrent);

        Assert.Equal(0, result);
        Assert.Equal(1, device.Commands);
    }

    [Fact]
    public async Task ReadWriteAsync_CancellationStillPropagates()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SerialRecordingAndroidDevice device = new();
        device.Handler = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return "unreachable";
        };
        AdbDjiBoardClient client = new(device);
        using CancellationTokenSource cancellation = new();

        Task<int> read = client.ReadInt32Async(AdbDjiRegister.RotatingMotorCurrent, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public async Task ConnectAsync_RequiresRepeatedAvailabilityChecks()
    {
        FlakyAndroidBoardDevice device = new();
        AdbDjiBoardClient client = new(device);

        Assert.True(await client.ConnectAsync());
        Assert.Equal(3, device.AvailabilityChecks);
    }

    [Fact]
    public async Task ConnectAsync_ReturnsFalseWhenAvailabilityFluttersAfterConnect()
    {
        FlakyAndroidBoardDevice device = new() { FailOnCheck = 2 };
        AdbDjiBoardClient client = new(device);

        Assert.False(await client.ConnectAsync());
        Assert.Equal(2, device.AvailabilityChecks);
    }

    [Fact]
    public async Task ReadWriteAsync_TransientFailureReconnectsAndRetries()
    {
        int attempts = 0;
        SerialRecordingAndroidDevice device = new()
        {
            Handler = _ => Interlocked.Increment(ref attempts) == 1
                ? Task.FromException<string>(new AdbCommandException(1, string.Empty, "error: device not found"))
                : Task.FromResult("Resp message, len = 9, data:\r\n  00 a0 c8 c4 8d 4c 1d 00 00 "),
        };
        AdbDjiBoardClient client = new(device);

        int value = await client.ReadInt32Async(AdbDjiRegister.RotatingMotorCurrent);

        // 首次“设备不存在”按连接抖动处理：重连后重发，不把抖动抛给上层。
        Assert.Equal(7500, value);
        Assert.Equal(2, device.Commands);
        Assert.Equal(1, device.ConnectCalls);
    }

    [Fact]
    public async Task ReadWriteAsync_TransientFailureExhaustionPropagates()
    {
        SerialRecordingAndroidDevice device = new()
        {
            Handler = _ => Task.FromException<string>(new AdbCommandException(1, string.Empty, "error: device not found")),
        };
        AdbDjiBoardClient client = new(device);

        await Assert.ThrowsAsync<AdbCommandException>(
            () => client.ReadInt32Async(AdbDjiRegister.RotatingMotorCurrent));
        Assert.Equal(3, device.Commands);
        Assert.Equal(2, device.ConnectCalls);
    }

    private sealed class FlakyAndroidBoardDevice : HardwareDeviceBase, IAndroidBoardDevice
    {
        public FlakyAndroidBoardDevice()
            : base("FakeBoard", HardwareDeviceTypes.AdbAndroid, "HSW_PluginAdbAndroid", HardwareCategory.AndroidDevice)
        {
        }

        public string SerialNumber => "FLAKY-SERIAL";

        public int FailOnCheck { get; init; } = int.MaxValue;

        public int AvailabilityChecks { get; private set; }

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
        {
            AvailabilityChecks++;
            return Task.FromResult(AvailabilityChecks != FailOnCheck);
        }

        public Task<string> ExecuteAdbAsync(
            IReadOnlyList<string> arguments,
            AndroidCommandKind kind,
            CancellationToken cancellationToken = default)
            => Task.FromResult("Resp message, len = 9, data:\r\n  00 a0 c8 c4 8d 4c 1d 00 00 ");
    }

    private sealed class SerialRecordingAndroidDevice : HardwareDeviceBase, IAndroidDevice
    {
        private const string SampleResponse =
            "Resp message, len = 9, data:\r\n  00 a0 c8 c4 8d 4c 1d 00 00 ";

        private int _active;

        public SerialRecordingAndroidDevice()
            : base("FakeAndroid", HardwareDeviceTypes.AdbAndroid, "HSW_PluginAdbAndroid", HardwareCategory.AndroidDevice)
        {
        }

        public string SerialNumber => "FAKE-SERIAL";

        public int MaxConcurrency { get; private set; }

        public int Commands { get; private set; }

        public int ConnectCalls { get; private set; }

        /// <summary>为空时返回成功样例；设置后用于模拟超时、无法解析或阻塞。</summary>
        public Func<CancellationToken, Task<string>>? Handler { get; set; }

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
        {
            ConnectCalls++;
            return Task.FromResult(true);
        }

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public async Task<string> ExecuteAdbAsync(
            IReadOnlyList<string> arguments,
            AndroidCommandKind kind,
            CancellationToken cancellationToken = default)
        {
            int active = Interlocked.Increment(ref _active);
            MaxConcurrency = Math.Max(MaxConcurrency, active);
            Commands++;
            try
            {
                if (Handler is { } handler)
                {
                    return await handler(cancellationToken);
                }

                await Task.Delay(30, cancellationToken);
                return SampleResponse;
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }
}
