using AppFramework.Core.Internationalization;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperVisionTestEngineTests
{
    [Fact]
    public async Task RunAsync_AllItemsPass_ReturnsNineNumericAndBooleanResults()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        RightWiperVisionProfileSection profile = CreateProfile();
        RightWiperVisionTestEngine engine = CreateEngine(plc, board, profile);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-VISION");

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        Assert.True(result.OverallOk);
        Assert.Null(result.Error);
        Assert.Equal(9, result.NumericResults.Count);
        Assert.All(result.NumericResults, item => Assert.True(item.IsOk));
        Assert.Equal(120d, result.NumericResults.Single(item => item.TestName == profile.LoadSpeed.TestName).Value!.Value, 3);
        Assert.Equal(135, result.NumericResults.Single(item => item.TestName == profile.ClosedLoopSpeed.TestName).Value);
        Assert.Equal(0d, result.NumericResults.Single(item => item.TestName == profile.ZeroLocationAngle.TestName).Value);
        Assert.True(result.RotationDirectionPassed);
        Assert.Equal(1, result.RotationDirectionRaw);
        Assert.True(result.TakebackHallPassed);
        Assert.Equal("1,0,0,1", string.Join(",", result.TakebackHallSequence!));
        Assert.Contains(board.Writes, write => write.Register == AdbDjiRegister.OutputTerminalRotationalSpeedControl && write.Value == profile.FirstSpeed);
        Assert.Contains(board.Writes, write => write.Register == AdbDjiRegister.OutputTerminalRotationalSpeedControl && write.Value == profile.SecondSpeed);
        Assert.Equal(0, board.Writes[^1].Value);
        Assert.DoesNotContain(AdbDjiRegister.RotationalVoltageControl, board.Writes.Select(write => write.Register));
    }

    [Fact]
    public async Task RunAsync_DirectionMismatch_MarksOverallFailed()
    {
        FakePlcTransport plc = CreatePlc(direction: 0);
        FakeBoardClient board = CreateBoard();
        RightWiperVisionProfileSection profile = CreateProfile();
        RightWiperVisionTestEngine engine = CreateEngine(plc, board, profile);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-VISION-NG");

        Assert.True(result.Completed);
        Assert.False(result.OverallOk);
        Assert.False(result.RotationDirectionPassed);
        Assert.Equal(0, result.RotationDirectionRaw);
    }

    [Fact]
    public async Task RunAsync_CameraTriggerLeftAtOne_ResetsBeforeTrigger()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        // 上一轮中止遗留：触发位停在 1，若直接再写 1 没有上升沿，PLC 不会触发拍照。
        plc.Set(addresses.CameraTrigger, (ushort)1);
        RightWiperVisionTestEngine engine = CreateEngine(plc, CreateBoard(), CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-VISION-STUCK").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        List<ushort> triggerWrites = plc.Writes
            .Where(write => write.Address == addresses.CameraTrigger)
            .Select(write => (ushort)write.Value)
            .ToList();
        Assert.Equal(new ushort[] { 0, 1, 0 }, triggerWrites);
    }

    [Fact]
    public async Task RunAsync_BoardCommandWedged_TimesOutAsControlledNg()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        board.BlockReadRegister = AdbDjiRegister.RotatingMotorCurrent;
        RightWiperVisionTestEngine engine = CreateEngine(
            plc, board, CreateProfile(), boardCommandWatchdog: TimeSpan.FromMilliseconds(100));

        RightWiperTestSnapshot result = await engine.RunAsync("SN-VISION-WEDGED").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Completed);
        Assert.Equal(
            string.Format(LanguageManager.Instance["RW_Error_BoardCommandTimeout"], 100),
            result.Error);
    }

    [Fact]
    public async Task RunAsync_PlcReadyAttemptsAndTimeout_ComeFromProfile()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        Func<string, object?> inner = plc.ReadOverride!;
        plc.ReadOverride = address => address == addresses.CylinderReady ? (object)(ushort)0 : inner(address);
        RightWiperVisionProfileSection profile = CreateProfile();
        profile.PlcReadyTimeoutSeconds = 0.05;
        profile.PlcReadyMaxAttempts = 3;
        List<string> progress = [];
        RightWiperVisionTestEngine engine = CreateEngine(plc, CreateBoard(), profile, progress: progress.Add);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-VISION-ATTEMPTS").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Completed);
        Assert.Equal(
            string.Format(LanguageManager.Instance["RW_Error_PlcReadyTimeout"], 50),
            result.Error);
        Assert.Equal(3, plc.Writes.Count(write => write.Address == addresses.CylinderControl && write.Value is ushort value && value == 1));
        Assert.Contains(
            string.Format(LanguageManager.Instance["RW_Log_PlcReadyRetry"], addresses.CylinderReady, 50, 1, 3),
            progress);
    }

    private static RightWiperVisionProfileSection CreateProfile() => new()
    {
        ClosedLoopReadTimes = 3,
        ClosedLoopReadIntervalMs = 1,
        SpeedCoefficient = 0.12,
        PlcUnloadReadSeconds = 0,
        PlcLoadReadSeconds = 0.01,
        LayoutPauseSeconds = 0,
        TakebackPauseSeconds = 0,
    };

    private static FakePlcTransport CreatePlc(ushort direction = 1)
    {
        FakePlcTransport plc = new();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        plc.Set(addresses.Alarm, (ushort)0);
        plc.SetReady(addresses.CylinderReady);
        plc.SetReady(addresses.LoadReady);
        plc.SetReady(addresses.PhotoReady);
        // 拍照反馈按真实时序建模：写触发位 1 后 PLC 置反馈位，软件清零反馈位后保持 0。
        bool cameraFeedbackPending = false;
        plc.Written = (address, value) =>
        {
            if (address == addresses.CameraTrigger && value is ushort trigger && trigger == 1)
            {
                cameraFeedbackPending = true;
            }
            else if (address == addresses.CameraReady)
            {
                cameraFeedbackPending = false;
            }
        };
        plc.ReadOverride = address => address == addresses.CameraReady
            ? (cameraFeedbackPending ? (object)(ushort)1 : (object)(ushort)0)
            : null;
        plc.Set(addresses.RotationalSpeed, 1000f);
        plc.Set(addresses.RotationDirection, direction);
        plc.Set(addresses.ZeroAngle, 0d);
        return plc;
    }

    private static FakeBoardClient CreateBoard()
    {
        FakeBoardClient board = new();
        board.EnqueueRead(AdbDjiRegister.RotatingMotorCurrent, 40, 40, 40, 50, 5);
        board.EnqueueRead(AdbDjiRegister.OutputTerminalRotationalSpeed, 135);
        board.EnqueueRead(AdbDjiRegister.ZeroHallState, 1, 0, 0, 1);
        board.EnqueueRead(AdbDjiRegister.PotentiometerVoltage, 1350, 1800);
        board.EnqueueRead(AdbDjiRegister.SteppingMotorSwingsOutCurrent, 100);
        return board;
    }

    private static RightWiperVisionTestEngine CreateEngine(
        FakePlcTransport plc,
        FakeBoardClient board,
        RightWiperVisionProfileSection profile,
        TimeSpan? boardCommandWatchdog = null,
        Action<string>? progress = null)
        => new(
            plc,
            board,
            profile,
            new RightWiperStationSection
            {
                PlcCommandTimeoutMs = 1000,
            },
            RightWiperPlcAddresses.CreateForStation(1),
            1,
            "工位1",
            "测试档案",
            delay: static (_, _) => Task.CompletedTask,
            clock: static () => new DateTime(2026, 11, 27, 8, 0, 0),
            progress: progress,
            boardCommandWatchdog: boardCommandWatchdog);
}
