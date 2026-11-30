using System.Reflection;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.States;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperTestEngineTests
{
    [Fact]
    public async Task RunAsync_AllItemsPass_ReturnsBooleanTrueAndNineNumericResults()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        RightWiperProfileSection profile = CreateProfile();
        RightWiperTestEngine engine = CreateEngine(plc, board, profile);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-001");

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        Assert.True(result.OverallOk);
        Assert.Equal(9, result.NumericResults.Count);
        Assert.All(result.NumericResults, item => Assert.True(item.IsOk));
        Assert.True(result.RotationDirectionPassed);
        Assert.True(result.TakebackHallPassed);
        Assert.Equal(new[] { 1, 1, 0, 1 }, result.TakebackHallSequence);
        Assert.Contains(plc.Writes, write => write.Value is ushort value && value == 2);
        Assert.Contains(board.Writes, write => write.Register == AdbDjiRegister.OutputTerminalRotationalSpeedControl && write.Value == 0);
    }

    [Fact]
    public async Task RunAsync_WrongDirectionAndHall_ReturnsFalseWithoutNumericProxy()
    {
        FakePlcTransport plc = CreatePlc(direction: 0);
        FakeBoardClient board = CreateBoard(hallLoad: [1, 1, 1], hallTakeback: [0, 0, 0]);
        RightWiperTestEngine engine = CreateEngine(plc, board, CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-002");

        Assert.True(result.Completed);
        Assert.False(result.OverallOk);
        Assert.False(result.RotationDirectionPassed);
        Assert.False(result.TakebackHallPassed);
        Assert.Equal(0, result.RotationDirectionRaw);
        Assert.DoesNotContain(result.NumericResults, item => item.TestName.Contains("旋向") || item.TestName.Contains("霍尔"));
    }

    [Fact]
    public async Task RunAsync_BoardFailureAfterStart_LeavesUnfinishedItemsNullAndCleansUp()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses plcAddresses = RightWiperPlcAddresses.CreateForStation(1);
        FakeBoardClient board = new();
        board.EnqueueRead(AdbDjiRegister.RotatingMotorCurrent, 10, 11);
        board.ThrowOnEmptyRead = true;
        RightWiperTestEngine engine = CreateEngine(plc, board, CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-003");

        Assert.False(result.Completed);
        Assert.False(result.OverallOk);
        Assert.NotNull(result.Error);
        Assert.Contains(result.NumericResults, item => item.Value is null && item.IsOk is null);
        Assert.Null(result.RotationDirectionPassed);
        Assert.Null(result.TakebackHallPassed);
        Assert.Contains(plc.Writes, write => write.Address == plcAddresses.CameraReady && write.Value is ushort cameraReady && cameraReady == 0);
        Assert.Contains(board.Writes, write => write.Register == AdbDjiRegister.OutputTerminalRotationalSpeedControl && write.Value == 0);
        Assert.Contains(plc.Writes, write => write.Value is ushort value && value == 0);
    }

    [Fact]
    public async Task RunAsync_CancellationAfterStart_ReturnsIncompleteSnapshot()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        RightWiperTestEngine engine = CreateEngine(plc, board, CreateProfile());
        using CancellationTokenSource cts = new();
        cts.Cancel();

        RightWiperTestSnapshot result = await engine.RunAsync("SN-004", cts.Token);

        Assert.False(result.Completed);
        Assert.Equal("测试已取消", result.Error);
        Assert.Null(result.RotationDirectionPassed);
        Assert.Null(result.TakebackHallPassed);
    }

    [Fact]
    public async Task PreemptivePoll_RequiresBothScanSignalAndOwnPlcStart()
    {
        PreemptivePlcProxy firstProxy = (PreemptivePlcProxy)DispatchProxy.Create<IPlcClient, PreemptivePlcProxy>();
        PreemptivePlcProxy secondProxy = (PreemptivePlcProxy)DispatchProxy.Create<IPlcClient, PreemptivePlcProxy>();
        IPlcClient firstPlc = (IPlcClient)firstProxy;
        IPlcClient secondPlc = (IPlcClient)secondProxy;
        RightWiperContext first = new(1, "工位1", "档案", firstPlc, new FakeBoardClient());
        RightWiperContext second = new(2, "工位2", "档案", secondPlc, new FakeBoardClient());
        RecordingClaimSource claims = new();
        first.AttachPreemptiveClaimSource(claims);
        second.AttachPreemptiveClaimSource(claims);
        await first.StateMachine.StartAsync(RightWiperStates.Wait);
        await second.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            await first.SignalPreemptiveScanAsync();
            await second.SignalPreemptiveScanAsync();

            await first.PollIdleAsync();
            await second.PollIdleAsync();
            Assert.Equal(0, claims.Count);

            firstProxy.Values[first.Addresses.Start] = 1;
            await first.PollIdleAsync();
            Assert.Equal(1, claims.Count);

            secondProxy.Values[second.Addresses.Start] = 1;
            await second.PollIdleAsync();
            Assert.Equal(2, claims.Count);
        }
        finally
        {
            await first.StateMachine.StopAsync();
            await second.StateMachine.StopAsync();
        }
    }

    [Fact]
    public void NumericJudgement_UsesRangeAndCompensation()
    {
        RightWiperNumericItemSetting item = new()
        {
            TestName = "电流",
            Unit = "mA",
            RangeText = "[10,20];",
            CoefficientK = 2,
            CoefficientB = -1,
        };

        RightWiperNumericTestResult passed = item.Judge(10);
        RightWiperNumericTestResult failed = item.Judge(20);
        RightWiperNumericTestResult unfinished = item.Judge(null);

        Assert.True(passed.IsOk);
        Assert.Equal(19, passed.Value);
        Assert.False(failed.IsOk);
        Assert.Null(unfinished.Value);
        Assert.Null(unfinished.IsOk);
    }

    [Fact]
    public void PlcAddresses_FourStationsAreIsolated()
    {
        RightWiperPlcAddresses first = RightWiperPlcAddresses.CreateForStation(1);
        RightWiperPlcAddresses fourth = RightWiperPlcAddresses.CreateForStation(4);

        Assert.Equal("500", first.Start);
        Assert.Equal("503", fourth.Start);
        Assert.Equal("600", first.ZeroAngle);
        Assert.Equal("606", fourth.ZeroAngle);
        Assert.Equal("210", first.RotationalSpeed);
        Assert.Equal("216", fourth.RotationalSpeed);
    }

    [Fact]
    public void Contexts_FourStationsOwnSeparateMachinesAndPendingBarcodes()
    {
        RightWiperContext[] contexts = Enumerable.Range(1, 4)
            .Select(number => new RightWiperContext(
                number,
                $"工位{number}",
                "档案",
                DispatchProxy.Create<IPlcClient, UnusedPlcProxy>(),
                new FakeBoardClient()))
            .ToArray();
        contexts[0].ProfileName = "仅一工位";
        contexts[0].SetPendingBarcode("SN-FIRST");

        Assert.Equal(4, contexts.Select(context => context.StateMachine).Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(contexts, context => Assert.Equal(context.StationName, context.StateMachine.Name));
        Assert.Equal("仅一工位", contexts[0].ProfileName);
        Assert.All(contexts.Skip(1), context => Assert.Equal("档案", context.ProfileName));
        Assert.NotEqual(contexts[0].Addresses.Start, contexts[3].Addresses.Start);
    }

    private static RightWiperTestEngine CreateEngine(
        FakePlcTransport plc,
        FakeBoardClient board,
        RightWiperProfileSection profile)
        => new(
            plc,
            board,
            profile,
            new RightWiperStationSection
            {
                AdbCommandTimeoutMs = 1000,
                PlcCommandTimeoutMs = 1000,
                PlcReadyTimeoutMs = 1000,
            },
            RightWiperPlcAddresses.CreateForStation(1),
            1,
            "工位1",
            "测试档案",
            delay: (_, _) => Task.CompletedTask,
            clock: () => new DateTime(2026, 11, 27, 8, 0, 0));

    private static RightWiperProfileSection CreateProfile()
    {
        RightWiperProfileSection profile = new()
        {
            FirstSpeed = 135,
            SecondSpeed = 115,
            ClosedLoopReadTimes = 10,
            ClosedLoopReadIntervalMs = 1,
            PlcUnloadReadSeconds = 0,
            PlcLoadReadSeconds = 0.01,
            LayoutPauseSeconds = 0,
            TakebackPauseSeconds = 0,
        };
        return profile;
    }

    private static FakePlcTransport CreatePlc(ushort direction = 1)
    {
        FakePlcTransport plc = new();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        plc.Set(addresses.Alarm, (ushort)0);
        plc.SetReady(addresses.CylinderReady);
        plc.SetReady(addresses.LoadReady);
        plc.SetReady(addresses.PhotoReady);
        plc.SetReady(addresses.CameraReady);
        plc.Set(addresses.RotationDirection, direction);
        plc.Set(addresses.RotationalSpeed, 1000f);
        plc.Set(addresses.ZeroAngle, 0d);
        return plc;
    }

    private static FakeBoardClient CreateBoard(
        int[]? hallLoad = null,
        int[]? hallTakeback = null)
    {
        FakeBoardClient board = new();
        board.EnqueueRead(AdbDjiRegister.RotatingMotorCurrent, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 50, 0);
        board.EnqueueRead(AdbDjiRegister.OutputTerminalRotationalSpeed, 135);
        board.EnqueueRead(AdbDjiRegister.PotentiometerVoltage, 1350, 1800);
        board.EnqueueRead(AdbDjiRegister.SteppingMotorSwingsOutCurrent, 100);
        board.EnqueueRead(AdbDjiRegister.ZeroHallState, hallLoad ?? [1, 1, 0]);
        board.EnqueueRead(AdbDjiRegister.ZeroHallState, hallTakeback ?? [1, 1, 1]);
        return board;
    }

    private sealed class RecordingClaimSource : IPreemptiveClaimSource
    {
        public int Count { get; private set; }

        public Task<string?> ClaimAsync()
        {
            Count++;
            return Task.FromResult<string?>(null);
        }
    }

    private class PreemptivePlcProxy : DispatchProxy
    {
        public Dictionary<string, ushort> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_IsConnected")
            {
                return true;
            }

            if (targetMethod?.Name == "ReadAsync" && targetMethod.IsGenericMethod && args?[0] is string address)
            {
                Type valueType = targetMethod.GetGenericArguments()[0];
                object value = Values.TryGetValue(address, out ushort current) ? current : Activator.CreateInstance(valueType)!;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(valueType).Invoke(null, [value]);
            }

            return targetMethod?.ReturnType == typeof(Task)
                ? Task.CompletedTask
                : targetMethod?.ReturnType.IsValueType == true
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null;
        }
    }

    private class UnusedPlcProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.ReturnType == typeof(Task)
            ? Task.CompletedTask
            : targetMethod?.ReturnType.IsValueType == true
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
    }
}
