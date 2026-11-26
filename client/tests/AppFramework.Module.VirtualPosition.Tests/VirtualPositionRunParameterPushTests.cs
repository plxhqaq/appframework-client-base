using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 档案参数下发 <see cref="VirtualPositionContext.PushRunParametersToPlcAsync"/> 的确定性回归：
/// 与旧程序 LoadArchiveParams 同口径——启始/终止角度按档案原值下发（不乘减速比），
/// 四路速度乘电机减速比换算到电机侧；减速比分母为 0 时按 1 处理。
/// 另锁定浮点寄存器必须以 float 写入（写成 double 会多占寄存器、后续地址全部错位）。
///
/// 依 R1 与 TorqueTest 的对应用例各自独立成文（同为虚位模块自己的下发契约，不共享替身）。
/// </summary>
public sealed class VirtualPositionRunParameterPushTests
{
    /// <summary>记录写入值的假 PLC：本组用例只考察下发内容，不模拟连接与读取。</summary>
    private sealed class RecordingPlcClient : HardwareDeviceBase, IPlcClient
    {
        public RecordingPlcClient() : base("VpPushFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc) { }

        public Dictionary<string, object?> Writes { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsConnected => true;

        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
        {
            Writes[address] = value;
            return Task.CompletedTask;
        }

        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        protected override void Dispose(bool disposing) { }
    }

    private static VirtualPositionContext NewContext(RecordingPlcClient plc, VirtualPositionProfileSection run)
        => new(1, "V1", "P1", plc)
        {
            Addresses = VirtualPositionPlcAddresses.CreateForStation(1),
            Profile = new TestProfile { ModuleSection = run },
        };

    [Fact]
    public async Task PushRunParameters_AnglesRawAndSpeedsScaledByReductionRatio()
    {
        RecordingPlcClient plc = new();
        VirtualPositionContext context = NewContext(plc, new VirtualPositionProfileSection
        {
            ReductionRatioNumerator = 18,
            ReductionRatioDenominator = 1,
            AngleLow = -10,
            AngleHigh = 50,
            SpeedPos = 2,
            SpeedNeg = 3,
            SpaceSpeedPos = 4,
            SpaceSpeedNeg = 5,
        });

        await context.PushRunParametersToPlcAsync();

        VirtualPositionPlcAddresses a = context.Addresses;
        Assert.IsType<float>(plc.Writes[a.TestStartPositionAddr]);
        Assert.IsType<float>(plc.Writes[a.TestGoSpeedAddr]);
        Assert.Equal(-10f, (float)plc.Writes[a.TestStartPositionAddr]!);
        Assert.Equal(50f, (float)plc.Writes[a.TestEndPositionAddr]!);
        Assert.Equal(36f, (float)plc.Writes[a.TestGoSpeedAddr]!);
        Assert.Equal(54f, (float)plc.Writes[a.TestReturnSpeedAddr]!);
        Assert.Equal(72f, (float)plc.Writes[a.TestSpaceGoSpeedAddr]!);
        Assert.Equal(90f, (float)plc.Writes[a.TestSpaceReturnSpeedAddr]!);
    }

    [Fact]
    public async Task PushRunParameters_ZeroDenominatorFallsBackToRatioOne()
    {
        RecordingPlcClient plc = new();
        VirtualPositionContext context = NewContext(plc, new VirtualPositionProfileSection
        {
            ReductionRatioNumerator = 18,
            ReductionRatioDenominator = 0,
            AngleLow = 30,
            AngleHigh = 60,
            SpeedPos = 7,
            SpeedNeg = 8,
        });

        await context.PushRunParametersToPlcAsync();

        VirtualPositionPlcAddresses a = context.Addresses;
        Assert.Equal(30f, (float)plc.Writes[a.TestStartPositionAddr]!);
        Assert.Equal(60f, (float)plc.Writes[a.TestEndPositionAddr]!);
        Assert.Equal(7f, (float)plc.Writes[a.TestGoSpeedAddr]!);
        Assert.Equal(8f, (float)plc.Writes[a.TestReturnSpeedAddr]!);
    }
}
