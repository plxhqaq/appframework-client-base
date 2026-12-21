using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using Xunit;

namespace AppFramework.Client.Tests.Plc;

public sealed class PlcBitOperationsTests
{
    [Fact]
    public void BitOperations_SetClearPulseAndCombine()
    {
        ushort value = 0;
        value = PlcBitOperations.SetBit(value, 3);
        Assert.True(PlcBitOperations.GetBit(value, 3));
        Assert.Equal((ushort)8, value);

        value = PlcBitOperations.Combine(value, (5, true), (3, false));
        Assert.False(PlcBitOperations.GetBit(value, 3));
        Assert.True(PlcBitOperations.GetBit(value, 5));
        Assert.Equal((ushort)32, value);

        ushort[] unpacked = PlcBitOperations.Unpack((ushort)0b101, 4).Select(b => b ? (ushort)1 : (ushort)0).ToArray();
        Assert.Equal(new ushort[] { 1, 0, 1, 0 }, unpacked);
        Assert.Equal((ushort)5, PlcBitOperations.Pack(new[] { true, false, true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlcBitOperations.GetBit(0, 16));
    }

    [Fact]
    public void RisingEdgeDetector_FirstSampleIsBaselineThenDetectsZeroToOne()
    {
        RisingEdgeDetector detector = new();
        Assert.False(detector.Update(true));
        Assert.False(detector.Update(true));
        Assert.False(detector.Update(false));
        Assert.True(detector.Update(true));
        Assert.False(detector.Update(true));
        detector.Reset();
        Assert.False(detector.Update(true));
    }

    [Fact]
    public void HeartbeatMonitor_DetectsTimeoutAndRecoversOnAck()
    {
        DateTimeOffset start = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        PlcHeartbeatMonitor monitor = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), start);
        Assert.False(monitor.IsWriteDue(start));
        Assert.True(monitor.IsWriteDue(start.AddSeconds(1)));
        Assert.False(monitor.EvaluateTimeout(start.AddSeconds(2)));
        Assert.True(monitor.EvaluateTimeout(start.AddSeconds(4)));
        Assert.True(monitor.IsTimedOut);
        monitor.MarkAcknowledged(start.AddSeconds(5));
        Assert.False(monitor.IsTimedOut);
        Assert.False(monitor.EvaluateTimeout(start.AddSeconds(5)));
    }

    [Fact]
    public void SignalMap_PresetsValidateAndGenerateAddresses()
    {
        PlcStationSignalMap legacy = PlcStationSignalMap.LegacyWordPreset(100, HardwareDeviceTypes.KeyenceMc);
        Assert.Equal("DM101", legacy.Trigger.Address);
        Assert.Equal(0, legacy.Trigger.BitIndex);
        Assert.Equal("DM101", legacy.Reset.Address);
        Assert.Equal(1, legacy.Reset.BitIndex);
        Assert.Equal("DM113", legacy.ResultOk.Address);
        Assert.Equal("DM114", legacy.ValidationFail.Address);
        Assert.Equal("DM120", legacy.BarcodeAddress);
        Assert.Empty(legacy.Validate());

        PlcStationSignalMap bits = PlcStationSignalMap.BitPreset(100, HardwareDeviceTypes.ModbusTcp);
        Assert.Equal(PlcSignalMode.StandaloneBit, bits.Trigger.Mode);
        Assert.Equal("100", bits.Trigger.Address);
        Assert.Equal("105", bits.Completion.Address);
        Assert.Equal("120", bits.BarcodeAddress);
        Assert.Empty(bits.Validate());

        PlcStationSignalMap keyenceBits = PlcStationSignalMap.LegacyWordPreset(10, HardwareDeviceTypes.KeyenceMc);
        Assert.Equal(new PlcSignalAddress(PlcSignalMode.WordBit, "DM11", 0), keyenceBits.Trigger);
        Assert.Equal("DM30", PlcAddressFormat.Word(HardwareDeviceTypes.KeyenceMc, 10, 20));
    }

    [Fact]
    public async Task HandshakeDriver_AtomicBitWritesAndValidationFailure()
    {
        FakePlcClient plc = new();
        PlcStationSignalMap map = new()
        {
            Trigger = new(PlcSignalMode.WordBit, "DM1", 0),
            Reset = new(PlcSignalMode.WordBit, "DM1", 1),
            ValidationFail = new(PlcSignalMode.WordBit, "DM14", 0),
            ResultOk = new(PlcSignalMode.WordBit, "DM13", 0),
            ResultNg = new(PlcSignalMode.WordBit, "DM13", 1),
            Completion = new(PlcSignalMode.WordBit, "DM10", 0),
            BarcodeAddress = "DM20"
        };
        PlcStationHandshakeDriver driver = new(map);

        await driver.WriteResultAsync(plc, isOk: true);
        Assert.Equal((ushort)1, plc.Words["DM13"]);
        Assert.Equal((ushort)1, plc.Words["DM10"]);

        await driver.WriteValidationFailureAsync(plc);
        Assert.Equal((ushort)2, plc.Words["DM13"]);
        Assert.Equal((ushort)1, plc.Words["DM14"]);

        await driver.ClearAsync(plc);
        Assert.Equal((ushort)0, plc.Words["DM13"]);
        Assert.Equal((ushort)0, plc.Words["DM10"]);
        Assert.Equal((ushort)0, plc.Words["DM14"]);

        plc.Words["DM1"] = 0;
        Assert.False(await driver.PollTriggerRisingAsync(plc, DateTimeOffset.UtcNow));
        plc.Words["DM1"] = 1;
        Assert.True(await driver.PollTriggerRisingAsync(plc, DateTimeOffset.UtcNow));
        Assert.False(await driver.PollTriggerRisingAsync(plc, DateTimeOffset.UtcNow));

        PlcStationSignalMap bitMap = PlcStationSignalMap.BitPreset(0, HardwareDeviceTypes.ModbusTcp);
        PlcStationHandshakeDriver bitDriver = new(bitMap);
        await bitDriver.WriteResultAsync(plc, isOk: false);
        Assert.True(plc.Bits["4"]);
        Assert.True(plc.Bits["5"]);
        await bitDriver.WriteValidationFailureAsync(plc);
        Assert.True(plc.Bits["4"]);
        Assert.True(plc.Bits["2"]);
    }

    [Fact]
    public async Task SignalIo_WordBitReadModifyWritePreservesOtherBits()
    {
        FakePlcClient plc = new();
        plc.Words["10"] = 0b1000;
        await PlcSignalIo.WriteAsync(plc, new(PlcSignalMode.WordBit, "10", 0), true);
        Assert.Equal((ushort)0b1001, plc.Words["10"]);
        await PlcSignalIo.WriteAsync(plc, new(PlcSignalMode.WordBit, "10", 3), false);
        Assert.Equal((ushort)0b0001, plc.Words["10"]);
        Assert.True(await PlcSignalIo.ReadAsync(plc, new(PlcSignalMode.WordBit, "10", 0)));
    }

    [Fact]
    public async Task InternalHeartbeat_WritesSequenceTimesOutAndRecoversOnEcho()
    {
        DateTimeOffset start = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        Dictionary<string, ushort> words = new(StringComparer.OrdinalIgnoreCase);
        PlcInternalHeartbeatChannel channel = new("DM50", "DM40", 1000, 3000, () => start);
        Assert.True(channel.IsEnabled);

        await channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (address, value, ct) => { words[address] = value; return Task.CompletedTask; }, start);
        Assert.False(words.ContainsKey("DM40"));
        Assert.False(channel.IsTimedOut);

        await channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (address, value, ct) => { words[address] = value; return Task.CompletedTask; }, start.AddSeconds(1));
        Assert.Equal((ushort)1, words["DM40"]);

        await channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (address, value, ct) => { words[address] = value; return Task.CompletedTask; }, start.AddSeconds(4));
        Assert.Equal((ushort)2, words["DM40"]);
        Assert.True(channel.IsTimedOut);

        words["DM50"] = 2;
        await channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (address, value, ct) => { words[address] = value; return Task.CompletedTask; }, start.AddSeconds(5));
        Assert.False(channel.IsTimedOut);

        PlcInternalHeartbeatChannel disabled = new(null, "", 1000, 3000, () => start);
        Assert.False(disabled.IsEnabled);
        await disabled.PollAsync(
            (_, _) => throw new InvalidOperationException("不应读写"),
            (_, _, _) => throw new InvalidOperationException("不应读写"), start);
    }

    [Fact]
    public async Task ChangeReplyHeartbeat_MirrorsRequestStateAndTimesOutWhenStuck()
    {
        DateTimeOffset start = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        Dictionary<string, ushort> words = new(StringComparer.OrdinalIgnoreCase);
        List<ushort> replies = [];
        PlcChangeReplyHeartbeatChannel channel = new("DM3000", "DM3002", 100, 3000, () => start);
        Assert.True(channel.IsEnabled);

        Task Poll(DateTimeOffset now) => channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (address, value, ct) => { words[address] = value; replies.Add(value); return Task.CompletedTask; }, now);

        await Poll(start);
        Assert.Empty(replies);
        Assert.False(channel.IsTimedOut);

        // PLC 写 DM3000=1：本机 DM3002 镜像写 1
        words["DM3000"] = 1;
        await Poll(start.AddMilliseconds(100));
        Assert.Equal<ushort>([1], replies);
        Assert.Equal((ushort)1, words["DM3002"]);
        Assert.False(channel.IsTimedOut);

        // DM3000 保持 1：不重复写，也不清零应答
        await Poll(start.AddMilliseconds(200));
        Assert.Equal<ushort>([1], replies);

        // PLC 写 DM3000=0：本机 DM3002 镜像写 0
        words["DM3000"] = 0;
        await Poll(start.AddMilliseconds(300));
        Assert.Equal<ushort>([1, 0], replies);
        Assert.Equal((ushort)0, words["DM3002"]);
        Assert.False(channel.IsTimedOut);

        // DM3000 再次 1→0：应答字同步跟随
        words["DM3000"] = 1;
        await Poll(start.AddMilliseconds(400));
        words["DM3000"] = 0;
        await Poll(start.AddMilliseconds(500));
        Assert.Equal<ushort>([1, 0, 1, 0], replies);
        Assert.Equal((ushort)0, words["DM3002"]);

        // PLC 卡在 1 不回到 0：超过超时窗口告警，且不重复写
        words["DM3000"] = 1;
        await Poll(start.AddMilliseconds(600));
        await Poll(start.AddSeconds(4));
        Assert.True(channel.IsTimedOut);
        Assert.Equal<ushort>([1, 0, 1, 0, 1], replies);

        // PLC 恢复发送 0：镜像写 0 并自动恢复
        words["DM3000"] = 0;
        await Poll(start.AddSeconds(4.1));
        Assert.Equal<ushort>([1, 0, 1, 0, 1, 0], replies);
        Assert.False(channel.IsTimedOut);

        PlcChangeReplyHeartbeatChannel disabled = new("DM3000", "", 100, 3000, () => start);
        Assert.False(disabled.IsEnabled);
        await disabled.PollAsync(
            (_, _) => throw new InvalidOperationException("不应读写"),
            (_, _, _) => throw new InvalidOperationException("不应读写"), start);
    }

    [Fact]
    public async Task ChangeReplyHeartbeat_WriteFailureRetriesSameStateTransition()
    {
        DateTimeOffset start = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        Dictionary<string, ushort> words = new(StringComparer.OrdinalIgnoreCase) { ["DM3000"] = 1 };
        PlcChangeReplyHeartbeatChannel channel = new("DM3000", "DM3002", 100, 3000, () => start);

        // 写 1 失败：保持未同步状态，下一轮仍按 DM3000=1 重试写 1
        await Assert.ThrowsAsync<InvalidOperationException>(() => channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (_, _, _) => throw new InvalidOperationException("写失败"), start));

        List<ushort> replies = [];
        await channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (address, value, ct) => { words[address] = value; replies.Add(value); return Task.CompletedTask; },
            start.AddMilliseconds(100));
        Assert.Equal<ushort>([1], replies);
        Assert.False(channel.IsTimedOut);

        // 写 0 失败：保持已写 1 的状态，下一轮按 DM3000=0 重试写 0
        words["DM3000"] = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (_, _, _) => throw new InvalidOperationException("写失败"), start.AddMilliseconds(200)));

        await channel.PollAsync(
            (address, ct) => Task.FromResult(words.GetValueOrDefault(address, (ushort)0)),
            (address, value, ct) => { words[address] = value; replies.Add(value); return Task.CompletedTask; },
            start.AddMilliseconds(300));
        Assert.Equal<ushort>([1, 0], replies);
        Assert.Equal((ushort)0, words["DM3002"]);
        Assert.False(channel.IsTimedOut);
    }

    private sealed class FakePlcClient : IPlcClient
    {
        public Dictionary<string, ushort> Words { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> Bits { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string Name => "fake";
        public string TypeId => HardwareDeviceTypes.ModbusTcp;
        public string DisplayTypeKey => "fake";
        public HardwareCategory Category => HardwareCategory.Plc;
        public HardwareConnectionState State => HardwareConnectionState.Connected;
        public bool IsConnected => true;
        public DateTimeOffset? ConnectedAt => null;
        public DateTimeOffset? LastDisconnectedAt => null;
        public bool AutoStart { get; set; }
        public bool AutoReconnect { get; set; }
        public int ReconnectIntervalSeconds { get; set; }
        public HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.ActiveProbe;
        public IHardwareAddressProvider? CommAddresses => null;
        public DateTimeOffset? LastHeartbeatOkAt => null;
        public event EventHandler<HardwareStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<HardwareLogEntry>? LogAppended { add { } remove { } }
        public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => [];
        public IReadOnlyList<HardwareLogEntry> LogEntries => [];
        public Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
        {
            if (typeof(T) == typeof(ushort)) return Task.FromResult((T)(object)Words.GetValueOrDefault(address, (ushort)0));
            if (typeof(T) == typeof(bool)) return Task.FromResult((T)(object)Bits.GetValueOrDefault(address));
            throw new NotSupportedException();
        }
        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
        {
            if (typeof(T) == typeof(ushort)) Words[address] = (ushort)(object)value!;
            else throw new NotSupportedException();
            return Task.CompletedTask;
        }
        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, object>>(new Dictionary<string, object>());
        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
            => Task.FromResult(Enumerable.Range(0, count).Select(i => Bits.GetValueOrDefault((int.Parse(address) + i).ToString())).ToArray());
        public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
        {
            Bits[address] = value;
            return Task.CompletedTask;
        }
        public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default) => Task.FromResult((ushort)0);
        public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default) => Task.FromResult((ushort)0);
        public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
