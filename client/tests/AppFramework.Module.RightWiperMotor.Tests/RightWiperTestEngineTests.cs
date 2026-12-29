using System.Reflection;
using AppFramework.Core.Internationalization;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperTestEngineTests
{
    [Fact]
    public async Task RunAsync_ExternalSensor_AllItemsPass_ReturnsNineNumericResults()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        RightWiperProfileSection profile = CreateProfile();
        List<TimeSpan> delays = [];
        RightWiperTestEngine engine = CreateEngine(plc, board, profile, delays);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-001");

        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        Assert.True(result.OverallOk);
        Assert.Null(result.Error);
        Assert.Equal(9, result.NumericResults.Count);
        Assert.All(result.NumericResults, item => Assert.True(item.IsOk));
        Assert.Equal(135, result.NumericResults.Single(item => item.TestName == profile.LoadSpeed.TestName).Value);
        Assert.Equal(100, result.NumericResults.Single(item => item.TestName == profile.ForwardLoadCurrent.TestName).Value);
        Assert.Equal(2.5, result.NumericResults.Single(item => item.TestName == profile.HeightDiff.TestName).Value);
        Assert.Contains(plc.Writes, write => write.Address == addresses.Start && write.Value is ushort value && value == 2);
        Assert.Contains(plc.Writes, write => write.Address == addresses.CylinderControl && write.Value is ushort value && value == 1);
        Assert.Contains(plc.Writes, write => write.Address == addresses.CylinderControl && write.Value is ushort value && value == 0);
        Assert.Contains(plc.Writes, write => write.Address == addresses.LoadControl && write.Value is ushort value && value == 1);
        Assert.Contains(plc.Writes, write => write.Address == addresses.LoadControl && write.Value is ushort value && value == 0);
        // 去负载在测试结束前：负载信号保持到测高完成后，等 ready 清零，最后才结束（Start=0）。
        int unloadIndex = plc.Writes.FindIndex(write => write.Address == addresses.LoadControl && write.Value is ushort value && value == 0);
        int lastTriggerIndex = plc.Writes.FindLastIndex(write => write.Address == addresses.HeightTrigger && write.Value is ushort value && value == 1);
        int finishIndex = plc.Writes.FindIndex(write => write.Address == addresses.Start && write.Value is ushort value && value == 0);
        Assert.True(unloadIndex > lastTriggerIndex);
        Assert.True(unloadIndex < finishIndex);
        // 静态电流在去负载之前读取：去负载后 PLC 随即断电。
        List<string> messages = [.. result.Messages];
        int staticIndex = messages.FindIndex(message => message == LanguageManager.Instance["RW_Log_StaticCurrent"]);
        int loadOffIndex = messages.FindIndex(message => message == LanguageManager.Instance["RW_Log_LoadOff"]);
        Assert.True(staticIndex >= 0);
        Assert.True(loadOffIndex > staticIndex);
        // 输出指令（含复位）都要等 ready 并同步清零：负载 2 次（加载/去负载）、气缸 4 次、
        // 拍照位 4 次（伸出/缩回两次测高，到位与回初始位各清零一次）。
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.LoadReady && write.Value is ushort value && value == 0));
        Assert.Equal(4, plc.Writes.Count(write => write.Address == addresses.CylinderReady && write.Value is ushort value && value == 0));
        Assert.Equal(4, plc.Writes.Count(write => write.Address == addresses.PhotoReady && write.Value is ushort value && value == 0));
        // 空载电压正转 1 次（正转空载）、反转 1 次（反转空载）；
        // 负载电压正转 2 次（负载采样复用伸出、缩回后切正转停机）、反转 1 次（测高缩回）。
        Assert.Equal(1, board.Writes.Count(write => write.Register == AdbDjiRegister.RotationalVoltageControl && write.Value == profile.TargetVoltageMv));
        Assert.Equal(1, board.Writes.Count(write => write.Register == AdbDjiRegister.RotationalVoltageControl && write.Value == -profile.TargetVoltageMv));
        Assert.Equal(2, board.Writes.Count(write => write.Register == AdbDjiRegister.RotationalVoltageControl && write.Value == profile.LoadVoltageMv));
        Assert.Equal(1, board.Writes.Count(write => write.Register == AdbDjiRegister.RotationalVoltageControl && write.Value == -profile.LoadVoltageMv));
        // 电压施加顺序：正转空载(+)、反转空载(-)、负载正转(+)、测高缩回反转(-)、缩回后切正转停机(+)。
        Assert.Equal(
            new[]
            {
                profile.TargetVoltageMv,
                -profile.TargetVoltageMv,
                profile.LoadVoltageMv,
                -profile.LoadVoltageMv,
                profile.LoadVoltageMv,
            },
            board.Writes
                .Where(write => write.Register == AdbDjiRegister.RotationalVoltageControl && write.Value != 0)
                .Select(write => write.Value)
                .ToList());
        // 每次给非零电压前都先发停止指令 0；负载伸出后停机、缩回后停机、静态电流读取前各补 1 次。
        List<(AdbDjiRegister Register, int Value)> voltageWrites = board.Writes
            .Where(write => write.Register == AdbDjiRegister.RotationalVoltageControl)
            .ToList();
        Assert.Equal(8, voltageWrites.Count(write => write.Value == 0));
        Assert.Equal(0, voltageWrites[0].Value);
        for (int i = 1; i < voltageWrites.Count; i++)
        {
            if (voltageWrites[i].Value != 0)
            {
                Assert.Equal(0, voltageWrites[i - 1].Value);
            }
        }
        Assert.Equal(2, board.Writes.Count(write => write.Register == AdbDjiRegister.ProductLayoutControl));
        Assert.DoesNotContain(AdbDjiRegister.OutputTerminalRotationalSpeed, board.Reads);
        Assert.Equal((profile.SampleTimes * 2) + profile.LoadSampleTimes + 1, board.Reads.Count(register => register == AdbDjiRegister.RotatingMotorCurrent));
        // 静态电流在去负载前、测试结束前读取，是整轮最后一次板卡读取。
        Assert.Equal(AdbDjiRegister.RotatingMotorCurrent, board.Reads[^1]);
        Assert.Contains(delays, delay => delay == TimeSpan.FromMilliseconds(profile.SampleIntervalMs));
    }

    [Fact]
    public async Task RunAsync_SampleInterval_UsesLargerOfProfileAndBoardCommandInterval()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        board.CommandInterval = TimeSpan.FromMilliseconds(800);
        RightWiperProfileSection profile = CreateProfile();
        profile.SampleIntervalMs = 100;
        profile.LoadSampleIntervalMs = 100;
        List<TimeSpan> delays = [];
        RightWiperTestEngine engine = CreateEngine(plc, board, profile, delays);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-SAMPLE-INTERVAL");

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        Assert.Contains(delays, delay => delay == TimeSpan.FromMilliseconds(800));
        Assert.DoesNotContain(delays, delay => delay == TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task RunAsync_HeightMove_OverlapsWithSwingSequence()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        FakeBoardClient board = CreateBoard();
        TaskCompletionSource swingInDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        board.Written = (register, value) =>
        {
            if (register == AdbDjiRegister.ProductLayoutControl && value == 0)
            {
                swingInDone.TrySetResult();
            }
        };
        bool swingFinishedWhileHeightWaiting = false;
        // 测高位确认必须等到摆臂翻回完成后才给出：若两步串行，摆臂翻回永远不会被触发（流程会卡住/超时）。
        plc.ReadOverrideAsync = async address =>
        {
            if (address == addresses.PhotoReady && !swingInDone.Task.IsCompleted)
            {
                await swingInDone.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                swingFinishedWhileHeightWaiting = true;
                return (ushort)1;
            }

            return null;
        };
        RightWiperTestEngine engine = CreateEngine(plc, board, CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-OVERLAP").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        Assert.True(swingFinishedWhileHeightWaiting);
    }

    [Fact]
    public async Task RunAsync_PlcAlarm_AbortsAsAlarmWithoutControlledFailure()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        plc.Set(addresses.Alarm, (ushort)1);
        RightWiperTestEngine engine = CreateEngine(plc, CreateBoard(), CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-ALARM");

        Assert.False(result.Completed);
        Assert.True(result.AlarmAborted);
        Assert.Equal(LanguageManager.Instance["RW_Error_PlcAlarm"], result.Error);
        // 复位流程：报警中止仍清理输出（Start 归零）。
        Assert.Contains(plc.Writes, write => write.Address == addresses.Start && write.Value is ushort value && value == 0);
    }

    [Fact]
    public async Task RunAsync_Height_UsesPhotoPositionTwiceForExtendAndRetractDifference()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        RightWiperProfileSection profile = CreateProfile();
        RightWiperTestEngine engine = CreateEngine(plc, board, profile);
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-HEIGHT");

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        // 先测缩回、再测伸出：加载段下降(C1)后抬升(C0) → 测高位(P1,T1,T0,P0)；
        // 再下降(C1)、抬升(C0) → 再次测高位(P1,T1,T0,P0)。触发位每次由软件给 0→1 上升沿，
        // 测完写 0 兜底，不依赖 PLC 自复位。
        List<string> sequence = plc.Writes
            .Where(write => write.Address == addresses.CylinderControl
                            || write.Address == addresses.PhotoControl
                            || write.Address == addresses.HeightTrigger)
            .Select(write => write.Address == addresses.HeightTrigger
                ? write.Value is ushort trigger ? $"T{trigger}" : "T?"
                : write.Address == addresses.PhotoControl
                    ? write.Value is ushort photo ? $"P{photo}" : "P?"
                    : write.Value is ushort cylinder ? $"C{cylinder}" : "C?")
            .ToList();
        Assert.Equal(
            new[] { "C1", "C0", "P1", "T1", "T0", "P0", "C1", "C0", "P1", "T1", "T0", "P0" },
            sequence);
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.HeightTrigger && write.Value is ushort value && value == 1));
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.HeightTrigger && write.Value is ushort value && value == 0));
        // 每次触发前回读触发位，确认边沿前提成立。
        Assert.True(plc.Reads.Count(address => address == addresses.HeightTrigger) >= 2);
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.HeightReady && write.Value is ushort value && value == 0));
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.PhotoControl && write.Value is ushort value && value == 1));
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.PhotoControl && write.Value is ushort value && value == 0));
        // 外摆必须发生在电机静止时；负载正转已复用完成伸出，外摆/收回之后进入缩回测试：
        // 气缸下降后停止(0)、反转(-)、切正转停止(0)、正转停止(0)，最后静态电流读取前再补停机 0。
        int lastActiveVoltageBeforeSwing = board.Writes
            .TakeWhile(write => !(write.Register == AdbDjiRegister.ProductLayoutControl))
            .Count(write => write.Register == AdbDjiRegister.RotationalVoltageControl && write.Value != 0);
        Assert.Equal(3, lastActiveVoltageBeforeSwing);
        int lastSwingInIndex = board.Writes.FindLastIndex(write => write.Register == AdbDjiRegister.ProductLayoutControl);
        List<(AdbDjiRegister Register, int Value)> heightVoltageWrites = board.Writes
            .Skip(lastSwingInIndex + 1)
            .Where(write => write.Register == AdbDjiRegister.RotationalVoltageControl)
            .ToList();
        Assert.Equal(
            new[] { 0, -profile.LoadVoltageMv, 0, profile.LoadVoltageMv, 0, 0 },
            heightVoltageWrites.Select(write => write.Value).ToList());
        // 测高顺序：先测伸出（复用负载正转，前往测高位与摆臂外摆/收回并行）→ 再测缩回。
        List<string> messages = [.. result.Messages];
        int swingOutTextIndex = messages.FindIndex(message => message == LanguageManager.Instance["RW_Log_SwingOut"]);
        int retractMeasureIndex = messages.FindIndex(message => message == LanguageManager.Instance["RW_Log_HeightCylinderUpRetracted"]);
        int extendMeasureIndex = messages.FindIndex(message => message == LanguageManager.Instance["RW_Log_HeightCylinderUpExtend"]);
        Assert.True(extendMeasureIndex >= 0);
        Assert.True(retractMeasureIndex >= 0);
        Assert.True(extendMeasureIndex < swingOutTextIndex);
        Assert.True(retractMeasureIndex > swingOutTextIndex);
        // 高度由 PLC 计算，上位机不再做差值处理，最终结果取伸出高度（2.5）。
        Assert.Equal(2.5, result.NumericResults.Single(item => item.TestName == profile.HeightDiff.TestName).Value);
    }

    [Fact]
    public async Task RunAsync_HeightTriggerLeftAtOne_ResetsBeforeEachTrigger()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        // 上一轮中止遗留：触发位停在 1，若直接再写 1 没有上升沿，PLC 不会测高。
        plc.Set(addresses.HeightTrigger, (ushort)1);
        RightWiperTestEngine engine = CreateEngine(plc, CreateBoard(), CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-TRIGGER-STUCK").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        List<ushort> triggerWrites = plc.Writes
            .Where(write => write.Address == addresses.HeightTrigger)
            .Select(write => (ushort)write.Value)
            .ToList();
        // 首次触发前必须写 0 复位（并回读确认），之后每次测完写 0 兜底。
        Assert.Equal(new ushort[] { 0, 1, 0, 1, 0 }, triggerWrites);
    }

    [Fact]
    public async Task RunAsync_HeightFeedbackSlow_KeepsWaitingWithoutRetrigger()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        int heightReadyReads = 0;
        // PLC 测高耗时较长（现场 10-20 秒）：反馈晚到也必须持续等待，不能按就绪超时误判、也不能重复触发。
        plc.ReadOverride = address => address == addresses.HeightReady
            ? (++heightReadyReads > 3 ? (object)(ushort)1 : (object)(ushort)0)
            : null;
        RightWiperProfileSection slowProfile = CreateProfile();
        slowProfile.PlcReadyTimeoutSeconds = 0.05;
        RightWiperTestEngine engine = CreateEngine(plc, CreateBoard(), slowProfile);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-FEEDBACK-SLOW").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.HeightTrigger && write.Value is ushort value && value == 1));
    }

    [Fact]
    public async Task RunAsync_CylinderReadyMissing_ResendsOnceThenFailsAsControlledNg()
    {
        FakePlcTransport plc = CreatePlc(cylinderReady: false);
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        RightWiperProfileSection profile = CreateProfile();
        profile.PlcReadyTimeoutSeconds = 0.05;
        RightWiperTestEngine engine = CreateEngine(plc, CreateBoard(), profile);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-NO-CYLINDER-READY").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Completed);
        Assert.Equal(
            string.Format(LanguageManager.Instance["RW_Error_PlcReadyTimeout"], 50),
            result.Error);
        // 电平输出指令超时后重发一次（可安全重发），仍无确认则按受控失败收尾，工位自动回待机。
        Assert.Equal(2, plc.Writes.Count(write => write.Address == addresses.CylinderControl && write.Value is ushort value && value == 1));
        Assert.Contains(plc.Writes, write => write.Address == addresses.Start && write.Value is ushort value && value == 0);
    }

    [Fact]
    public async Task RunAsync_PlcReadyAttemptsAndTimeout_ComeFromProfile()
    {
        FakePlcTransport plc = CreatePlc(cylinderReady: false);
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        RightWiperProfileSection profile = CreateProfile();
        profile.PlcReadyTimeoutSeconds = 0.05;
        profile.PlcReadyMaxAttempts = 3;
        List<string> progress = [];
        RightWiperTestEngine engine = CreateEngine(plc, CreateBoard(), profile, progress: progress.Add);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-PROFILE-ATTEMPTS").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Completed);
        Assert.Equal(
            string.Format(LanguageManager.Instance["RW_Error_PlcReadyTimeout"], 50),
            result.Error);
        Assert.Equal(3, plc.Writes.Count(write => write.Address == addresses.CylinderControl && write.Value is ushort value && value == 1));
        Assert.Contains(
            string.Format(LanguageManager.Instance["RW_Log_PlcReadyRetry"], addresses.CylinderReady, 50, 1, 3),
            progress);
    }

    [Fact]
    public async Task RunAsync_BoardCommandWedged_TimesOutAsControlledNg()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        FakeBoardClient board = CreateBoard();
        board.BlockReadRegister = AdbDjiRegister.RotatingMotorCurrent;
        RightWiperTestEngine engine = CreateEngine(
            plc, board, CreateProfile(), boardCommandWatchdog: TimeSpan.FromMilliseconds(100));

        RightWiperTestSnapshot result = await engine.RunAsync("SN-BOARD-WEDGED").WaitAsync(TimeSpan.FromSeconds(10));

        // 主板命令滞留不再永久卡在测试中：硬上限到点按受控失败收尾并清理。
        Assert.False(result.Completed);
        Assert.False(result.AlarmAborted);
        Assert.Equal(
            string.Format(LanguageManager.Instance["RW_Error_BoardCommandTimeout"], 100),
            result.Error);
        Assert.Contains(plc.Writes, write => write.Address == addresses.Start && write.Value is ushort value && value == 0);
    }

    [Fact]
    public async Task RunAsync_BoardCommandWedged_EmergencyStopAbortsWithoutWaiting()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        Func<string, object?>? inner = plc.ReadOverride;
        int alarmReads = 0;
        // 主板命令滞留期间急停（PLC 报警位）拉高：看门狗必须立即中止本轮，不必等命令返回。
        plc.ReadOverride = address => address == addresses.Alarm
            ? (++alarmReads > 2 ? (object)(ushort)1 : (object)(ushort)0)
            : inner?.Invoke(address);
        FakeBoardClient board = CreateBoard();
        board.BlockReadRegister = AdbDjiRegister.RotatingMotorCurrent;
        RightWiperTestEngine engine = CreateEngine(
            plc, board, CreateProfile(), boardCommandWatchdog: TimeSpan.FromSeconds(30));

        RightWiperTestSnapshot result = await engine.RunAsync("SN-ESTOP").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Completed);
        Assert.True(result.AlarmAborted);
        Assert.Equal(LanguageManager.Instance["RW_Error_PlcAlarm"], result.Error);
    }

    [Fact]
    public async Task RunAsync_StepTimeout_AbortsStuckStepAndCleansUp()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        // 测高反馈永远不来：此前只能无限等待（PLC 不报警就永远卡住），单步超时必须兜底退出。
        plc.ReadOverride = address => address == addresses.HeightReady ? (object)(ushort)0 : null;
        RightWiperProfileSection profile = CreateProfile();
        profile.StepTimeoutSeconds = 2;
        RightWiperTestEngine engine = CreateEngine(plc, CreateBoard(), profile, realDelay: true);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-STEP-TIMEOUT").WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(result.Completed);
        Assert.False(result.AlarmAborted);
        // 错误信息指明卡在哪个步骤（含超时值），现场据此定位。
        Assert.Equal(
            string.Format(LanguageManager.Instance["RW_Error_StepTimeout"], "伸出到位与伸出测高", 2d),
            result.Error);
        // 超时仍按受控失败清理：停机、Start=0，工位可回到待机。
        Assert.Contains(plc.Writes, write => write.Address == addresses.Start && write.Value is ushort value && value == 0);
    }

    [Fact]
    public async Task RunAsync_LoadSpeed_ConvertsWithProfileCoefficient()
    {
        FakePlcTransport plc = CreatePlc(speed: 1125f);
        RightWiperProfileSection profile = CreateProfile();
        profile.SpeedCoefficient = 0.2;
        RightWiperTestEngine engine = CreateEngine(plc, CreateBoard(), profile);

        RightWiperTestSnapshot result = await engine.RunAsync("SN-COEFFICIENT");

        Assert.True(result.Completed, string.Join(" | ", result.Messages));
        Assert.Equal(225d, result.NumericResults.Single(item => item.TestName == profile.LoadSpeed.TestName).Value!.Value, 3);
    }

    [Fact]
    public async Task RunAsync_OutOfRangeValues_CompletesWithFailedResults()
    {
        FakePlcTransport plc = CreatePlc(speed: 2000f, heightExtend: 1.0f, heightRetract: 1.5f);
        FakeBoardClient board = CreateBoard(
            forwardCurrent: 100,
            reverseCurrent: 100,
            staticCurrent: 50,
            layoutVoltage: 1000,
            takebackCurrent: 1000,
            takebackVoltage: 1000,
            loadCurrent: 500);
        RightWiperTestEngine engine = CreateEngine(plc, board, CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-003");

        Assert.True(result.Completed);
        Assert.False(result.OverallOk);
        Assert.All(result.NumericResults, item => Assert.False(item.IsOk));
    }

    [Fact]
    public async Task RunAsync_BoardFailureAfterStart_LeavesUnfinishedItemsNullAndCleansUp()
    {
        FakePlcTransport plc = CreatePlc();
        RightWiperPlcAddresses plcAddresses = RightWiperPlcAddresses.CreateForStation(1);
        FakeBoardClient board = new();
        board.ThrowOnEmptyRead = true;
        RightWiperTestEngine engine = CreateEngine(plc, board, CreateProfile());

        RightWiperTestSnapshot result = await engine.RunAsync("SN-004");

        Assert.False(result.Completed);
        Assert.False(result.OverallOk);
        Assert.NotNull(result.Error);
        Assert.Equal(9, result.NumericResults.Count);
        Assert.All(result.NumericResults, item => Assert.Null(item.Value));
        Assert.Contains(plc.Writes, write => write.Address == plcAddresses.HeightReady && write.Value is ushort ready && ready == 0);
        Assert.Contains(board.Writes, write => write.Register == AdbDjiRegister.RotationalVoltageControl && write.Value == 0);
        Assert.Contains(board.Writes, write => write.Register == AdbDjiRegister.ProductLayoutControl && write.Value == 0);
        Assert.Contains(plc.Writes, write => write.Address == plcAddresses.Start && write.Value is ushort value && value == 0);
    }

    [Fact]
    public async Task RunAsync_CancellationAfterStart_ReturnsIncompleteSnapshot()
    {
        FakePlcTransport plc = CreatePlc();
        FakeBoardClient board = CreateBoard();
        RightWiperTestEngine engine = CreateEngine(plc, board, CreateProfile());
        using CancellationTokenSource cts = new();
        cts.Cancel();

        RightWiperTestSnapshot result = await engine.RunAsync("SN-005", cts.Token);

        Assert.False(result.Completed);
        Assert.Equal(LanguageManager.Instance["RW_Error_TestCancelled"], result.Error);
        Assert.All(result.NumericResults, item => Assert.Null(item.IsOk));
    }

    [Fact]
    public async Task ContextEngine_ForwardsProgressToSubscribers()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = new(
            1,
            "工位1",
            "测试档案",
            plc,
            CreateBoard(),
            new RightWiperStationSection
            {
                PlcCommandTimeoutMs = 1000,
            })
        {
            Profile = new TestProfile
            {
                ProfileName = "测试档案",
                ModuleId = RightWiperContext.ModuleIdValue,
                ModuleSection = CreateProfile(),
            },
        };
        TaskCompletionSource firstProgress = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> messages = [];
        context.ProgressReported += (_, e) =>
        {
            messages.Add(e.Message);
            firstProgress.TrySetResult();
        };
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            await context.SubmitSerialNumberAsync("SN-PROGRESS");
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Equal("SN-PROGRESS", context.SerialNumber);

            plc.Set(RightWiperPlcAddresses.CreateForStation(1).Start, (ushort)1);
            await context.PollIdleAsync();
            await firstProgress.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.NotEmpty(messages);
            Assert.All(messages, message => Assert.False(string.IsNullOrWhiteSpace(message)));
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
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
        Assert.Equal("590", first.HeightTrigger);
        Assert.Equal("593", fourth.HeightTrigger);
        Assert.Equal("600", first.HeightValue);
        Assert.Equal("606", fourth.HeightValue);
        Assert.Equal("620", first.HeightReady);
        Assert.Equal("626", fourth.HeightReady);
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

    [Fact]
    public async Task PollIdle_AutoScanOnStart_NoCode_EntersScanCheckAndStartsOnCode()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.AutoScanOnStart = true;
        context.ScanTimeoutMs = 5000;
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            // PLC 启动信号到来：无本地码且开自动扫码 → 进入等待扫码态（扫码路由据此触发扫码枪）
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await WaitForStateAsync(context, RightWiperStates.ScanCheck);

            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();

            // 扫码枪出码投递：等待扫码态消费后开始测试
            // 整轮流程使用真实节拍延时（含多次 500ms 整定），并行跑测时给足余量。
            await context.SubmitSerialNumberAsync("SN-AUTO");
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal("SN-AUTO", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task PollIdle_ManualCode_StartsDirectlyWithoutScanCheck()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.AutoScanOnStart = true;
        context.ScanTimeoutMs = 5000;
        List<string> visitedStates = [];
        context.StateMachine.StateChanged += (_, state) =>
        {
            lock (visitedStates)
            {
                visitedStates.Add(state);
            }
        };
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            // 手动设置码且未清空：启动信号应直接开始，不进入等待扫码、不触发扫码枪
            await context.SubmitSerialNumberAsync("SN-MANUAL");
            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();

            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            // 整轮流程使用真实节拍延时，并行跑测时给足余量。
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

            lock (visitedStates)
            {
                Assert.DoesNotContain(RightWiperStates.ScanCheck, visitedStates);
            }
            Assert.Equal("SN-MANUAL", context.CurrentSnapshot?.SerialNumber);
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task PollIdle_NoAutoScan_StartWithoutCode_ResetsStartAndIgnoresLateScanUntilNewStart()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.AutoScanOnStart = false;
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            // 未接入自动扫码且无序列号：误按启动必须写 Start=0 复位，不得保留本轮启动请求。
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Equal(string.Empty, context.SerialNumber);
            Assert.Contains(plc.Writes, write => write.Address == context.Addresses.Start && write.Value is ushort value && value == 0);

            // 复位后再扫码（未按启动）：不得开测。
            await context.SubmitSerialNumberAsync("SN-LATE");
            await context.PollIdleAsync();
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Null(context.CurrentSnapshot);

            // 必须先扫码再按启动：新启动信号到达后才校验并开始测试。
            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal("SN-LATE", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task PollIdle_AfterCompletedTest_SecondCycleStartsWithoutObservingStartZero()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.AutoScanOnStart = false;
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            await context.SubmitSerialNumberAsync("SN-ONE");
            TaskCompletionSource firstReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => firstReady.TrySetResult();
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await WaitForStateAsync(context, RightWiperStates.Wait);

            // 测试完成由上位机写回 Start=0；若下一轮 Start=1 在轮询读到 0 之前到来，
            // 仍须作为新启动请求触发，而不是被上一轮锁存吞掉。
            TaskCompletionSource secondReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => secondReady.TrySetResult();
            await context.SubmitSerialNumberAsync("SN-TWO");
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await secondReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal("SN-TWO", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task ScanCheck_Timeout_ReturnsToIdleAndClearsCode()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.AutoScanOnStart = true;
        context.ScanTimeoutMs = 100;
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await WaitForStateAsync(context, RightWiperStates.ScanCheck);

            // 扫码超时：上位机写 Start=0 复位本轮启动请求并回退待机，机构不得启动
            await WaitForStateAsync(context, RightWiperStates.Wait);
            Assert.Equal(string.Empty, context.SerialNumber);
            Assert.Null(context.CurrentSnapshot);
            Assert.Contains(plc.Writes, write => write.Address == context.Addresses.Start && write.Value is ushort value && value == 0);

            // 超时后 Start 已被清零，重新扫码但未按启动不得开测；重新 Start=1 后才启动新流程。
            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();
            await context.SubmitSerialNumberAsync("SN-AFTER-TIMEOUT");
            await context.PollIdleAsync();
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Null(context.CurrentSnapshot);

            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("SN-AFTER-TIMEOUT", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task ClearSerialNumber_WhileStartRequested_WritesStartZeroAndRequiresNewStart()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.AutoScanOnStart = false;
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);

            await context.ClearSerialNumberAndResetAsync();
            Assert.Contains(plc.Writes, write => write.Address == context.Addresses.Start && write.Value is ushort value && value == 0);

            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();
            await context.SubmitSerialNumberAsync("SN-AFTER-CLEAR");
            await context.PollIdleAsync();
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Null(context.CurrentSnapshot);

            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("SN-AFTER-CLEAR", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task ScanCheck_RejectedCode_ReturnsToWaitBeforePromptAndNextPlcStartBeginsNewCycle()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.Profile!.CodeRule = "SN-***";
        context.AutoScanOnStart = true;
        context.ScanTimeoutMs = 5000;

        using ManualResetEventSlim releasePrompt = new(false);
        TaskCompletionSource promptShown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource promptClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.ErrorReported += (_, _) =>
        {
            promptShown.TrySetResult();
            // 模拟表现层阻塞式居中弹窗：提示未关闭前调用线程不返回。
            releasePrompt.Wait();
            promptClosed.TrySetResult();
        };

        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await WaitForStateAsync(context, RightWiperStates.ScanCheck);

            await context.SubmitSerialNumberAsync("BAD-01");

            // 即使阻塞提示尚未关闭，流程也必须及时退出扫码态回到待机。
            await WaitForStateAsync(context, RightWiperStates.Wait);
            await promptShown.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Equal(string.Empty, context.SerialNumber);
            Assert.Contains(plc.Writes, write => write.Address == context.Addresses.Start && write.Value is ushort value && value == 0);

            // 关闭弹窗后若 PLC 仍保持 Start=1，重新扫码不得立即触发校验，须等 PLC 复位后再由启动沿触发。
            releasePrompt.Set();
            await promptClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.SubmitSerialNumberAsync("SN-002");
            await context.PollIdleAsync();
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Null(context.CurrentSnapshot);

            // 待机轮询观察到 PLC Start=0（复位）后，下一次 Start 0→1 上升沿才校验并开始新流程。
            plc.Set(context.Addresses.Start, (ushort)0);
            await context.PollIdleAsync();
            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal("SN-002", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            releasePrompt.Set();
            await context.StateMachine.StopAsync();
        }
    }

    [Theory]
    [InlineData(RightWiperContext.ModuleIdValue)]
    [InlineData(RightWiperContext.VisionModuleIdValue)]
    public async Task PollIdle_ExternalValidationRejected_ResetsAndNextPlcStartBeginsNewCycle(string moduleId)
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        List<string> validatedModules = [];
        DelegateScanExternalValidation validation = new((barcode, observedModuleId) =>
        {
            validatedModules.Add(observedModuleId);
            return barcode == "SN-MES-BAD" ? "MES 接口校验失败" : null;
        });
        RightWiperContext context = CreateStationContext(plc, CreateProfile(), moduleId, validation);
        context.AutoScanOnStart = false;

        using ManualResetEventSlim releasePrompt = new(false);
        TaskCompletionSource promptShown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource promptClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.ErrorReported += (_, _) =>
        {
            promptShown.TrySetResult();
            releasePrompt.Wait();
            promptClosed.TrySetResult();
        };

        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            await context.SubmitSerialNumberAsync("SN-MES-BAD");
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await promptShown.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Equal(string.Empty, context.SerialNumber);
            Assert.Contains(plc.Writes, write => write.Address == context.Addresses.Start && write.Value is ushort value && value == 0);
            Assert.Contains(moduleId, validatedModules);

            // 点掉弹窗后 PLC 尚未复位时，重新扫码只挂码，不得立即触发校验。
            releasePrompt.Set();
            await promptClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.SubmitSerialNumberAsync("SN-GOOD");
            await context.PollIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.DoesNotContain("SN-GOOD", validatedModules);

            // 即使当前无本地码且未开自动扫码，待机轮询仍须在 Start=0 时复位上升沿锁存；
            // 下一次 Start 0→1 才重新校验并开始新流程。
            plc.Set(context.Addresses.Start, (ushort)0);
            await context.PollIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain("SN-GOOD", validatedModules);
            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal("SN-GOOD", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            releasePrompt.Set();
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task PollIdle_RejectedCode_RaisesPromptWithoutBlockingPolling()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        context.Profile!.CodeRule = "SN-***";
        using ManualResetEventSlim releasePrompt = new(false);
        TaskCompletionSource promptShown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.ErrorReported += (_, _) =>
        {
            promptShown.TrySetResult();
            releasePrompt.Wait();
        };
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            await context.SubmitSerialNumberAsync("BAD-99");
            plc.Set(context.Addresses.Start, (ushort)1);

            // 提示在阻塞弹窗里等待时，待机轮询必须能正常返回，不能被弹窗卡住。
            await context.PollIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await promptShown.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Equal(string.Empty, context.SerialNumber);
            Assert.Contains(plc.Writes, write => write.Address == context.Addresses.Start && write.Value is ushort value && value == 0);
        }
        finally
        {
            releasePrompt.Set();
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task PollIdle_TestEntryFailure_ResetsStartAndNextScanWaitsForNewPlcStart()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        List<string> validated = [];
        DelegateScanExternalValidation validation = new((barcode, _) =>
        {
            validated.Add(barcode);
            return null;
        });
        RightWiperContext context = CreateStationContext(plc, CreateProfile(), externalValidation: validation);
        await context.StateMachine.StartAsync(RightWiperStates.Wait);

        // 调试命令占住主板闸，使校验通过后的测试进入阶段失败（尚未写 Start=2）。
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task debug = context.ExecuteBoardDebugAsync(async (_, _) =>
        {
            await release.Task;
            return 0;
        });
        TaskCompletionSource firstReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.ResultUpdated += (_, _) =>
        {
            if (!firstReady.Task.IsCompleted)
            {
                firstReady.TrySetResult();
            }
            else
            {
                secondReady.TrySetResult();
            }
        };

        try
        {
            await context.SubmitSerialNumberAsync("SN-ENTRY-FAIL");
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitForStateAsync(context, RightWiperStates.Wait);

            // 进入测试失败时上位机必须自己把 Start 清回 0，避免残留 1 被下一次扫码复用。
            Assert.Equal(["SN-ENTRY-FAIL"], validated);
            Assert.Contains(plc.Writes, write => write.Address == context.Addresses.Start && write.Value is ushort value && value == 0);

            await context.SubmitSerialNumberAsync("SN-WAIT-BUTTON");
            await context.PollIdleAsync();
            Assert.Equal(RightWiperStates.Wait, context.StateMachine.CurrentState);
            Assert.Equal(["SN-ENTRY-FAIL"], validated);

            release.TrySetResult();
            await debug;
            plc.Set(context.Addresses.Start, (ushort)1);
            await context.PollIdleAsync();
            await secondReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(["SN-ENTRY-FAIL", "SN-WAIT-BUTTON"], validated);
            Assert.Equal("SN-WAIT-BUTTON", context.CurrentSnapshot?.SerialNumber);
            Assert.True(context.CurrentSnapshot?.Completed);
        }
        finally
        {
            release.TrySetResult();
            await debug;
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public async Task Running_EntryRejectedByBusyBoard_EndsAsNgAndReturnsToWait()
    {
        FakePlcTransport plc = CreatePlc();
        await plc.ConnectAsync();
        RightWiperContext context = CreateStationContext(plc, CreateProfile());
        await context.StateMachine.StartAsync(RightWiperStates.Wait);

        // 长期不结束的调试命令占住主板闸：测试抢闸会被拒。
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task debug = context.ExecuteBoardDebugAsync(async (_, _) =>
        {
            await release.Task;
            return 0;
        });

        try
        {
            TaskCompletionSource resultReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            context.ResultUpdated += (_, _) => resultReady.TrySetResult();

            await context.SubmitSerialNumberAsync("SN-BUSY");
            await context.StartFromIdleAsync();
            await resultReady.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 抢闸失败必须折算成一条失败结果并正常复位，而不是把状态机打成只能重启的故障态。
            await WaitForStateAsync(context, RightWiperStates.Wait);
            Assert.Equal(MachineStatus.Running, context.StateMachine.Status);
            Assert.True(context.IsIdle);
            Assert.NotNull(context.CurrentSnapshot);
            Assert.False(context.CurrentSnapshot!.Completed);
            Assert.Equal(LanguageManager.Instance["RW_Error_BoardBusyTest"], context.CurrentSnapshot.Error);
        }
        finally
        {
            release.TrySetResult();
            await debug;
            await context.StateMachine.StopAsync();
        }
    }

    private static RightWiperContext CreateStationContext(
        FakePlcTransport plc,
        RightWiperProfileSection profile,
        string? moduleId = null,
        IScanExternalValidation? externalValidation = null)
        => new(1, "工位1", "测试档案", plc, CreateBoard(),
            moduleId: moduleId,
            externalValidation: externalValidation)
        {
            Profile = new TestProfile
            {
                ProfileName = "测试档案",
                ModuleId = moduleId ?? RightWiperContext.ModuleIdValue,
                ModuleSection = profile,
            },
        };

    private sealed class DelegateScanExternalValidation(Func<string, string, string?> validate) : IScanExternalValidation
    {
        public Task<string?> ValidateAsync(
            string barcode,
            int stationNumber,
            string stationName,
            string moduleId,
            CancellationToken cancellationToken = default)
            => Task.FromResult(validate(barcode, moduleId));
    }

    private static async Task WaitForStateAsync(RightWiperContext context, string stateName)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (context.StateMachine.CurrentState != stateName)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"等待状态 {stateName} 超时，当前状态 {context.StateMachine.CurrentState}");
            }

            await Task.Delay(20);
        }
    }

    private static RightWiperTestEngine CreateEngine(
        FakePlcTransport plc,
        FakeBoardClient board,
        RightWiperProfileSection profile,
        List<TimeSpan>? delays = null,
        TimeSpan? boardCommandWatchdog = null,
        bool realDelay = false,
        Action<string>? progress = null)
    {
        Func<TimeSpan, CancellationToken, Task> delay = realDelay
            ? (timeSpan, token) => Task.Delay(timeSpan, token)
            : (timeSpan, _) =>
            {
                delays?.Add(timeSpan);
                return Task.CompletedTask;
            };

        return new(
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
            delay: delay,
            clock: () => new DateTime(2026, 11, 27, 8, 0, 0),
            progress: progress,
            boardCommandWatchdog: boardCommandWatchdog);
    }

    private static RightWiperProfileSection CreateProfile() => new()
    {
        SampleTimes = 3,
        SampleIntervalMs = 1,
        LoadVoltageMv = 6000,
        LoadSampleTimes = 3,
        LoadSampleIntervalMs = 1,
        LoadReverseSeconds = 0,
        SpeedCoefficient = 0.12,
        LayoutPauseSeconds = 0,
        TakebackPauseSeconds = 0,
        HeightReverseSeconds = 0,
    };

    private static FakePlcTransport CreatePlc(
        float speed = 1125f,
        float heightExtend = 2.5f,
        float heightRetract = 5.0f,
        bool cylinderReady = true)
    {
        FakePlcTransport plc = new();
        RightWiperPlcAddresses addresses = RightWiperPlcAddresses.CreateForStation(1);
        plc.Set(addresses.Alarm, (ushort)0);
        if (cylinderReady)
        {
            plc.SetReady(addresses.CylinderReady);
        }

        plc.SetReady(addresses.LoadReady);
        plc.SetReady(addresses.PhotoReady);
        // 测高反馈按真实时序建模：写触发位 1 后 PLC 置反馈位，软件清零反馈位后保持 0。
        bool heightFeedbackPending = false;
        plc.Written = (address, value) =>
        {
            if (address == addresses.HeightTrigger && value is ushort trigger && trigger == 1)
            {
                heightFeedbackPending = true;
            }
            else if (address == addresses.HeightReady)
            {
                heightFeedbackPending = false;
            }
        };
        plc.ReadOverride = address => address == addresses.HeightReady
            ? (heightFeedbackPending ? (object)(ushort)1 : (object)(ushort)0)
            : null;

        plc.Set(addresses.RotationalSpeed, speed);
        // 测高先伸出（复用负载正转）、后缩回，两个极限位置各读一次，结果取伸出高度。
        plc.EnqueueRead(addresses.HeightValue, heightExtend, heightRetract);
        return plc;
    }

    private static FakeBoardClient CreateBoard(
        int forwardCurrent = 40,
        int reverseCurrent = 20,
        int staticCurrent = 5,
        int layoutVoltage = 1350,
        int takebackCurrent = 100,
        int takebackVoltage = 1800,
        int loadCurrent = 100,
        int samples = 3,
        int loadSamples = 3)
    {
        FakeBoardClient board = new();
        board.EnqueueRead(
            AdbDjiRegister.RotatingMotorCurrent,
            [
                .. Enumerable.Repeat(forwardCurrent, samples),
                .. Enumerable.Repeat(reverseCurrent, samples),
                .. Enumerable.Repeat(loadCurrent, loadSamples),
                staticCurrent,
            ]);
        board.EnqueueRead(AdbDjiRegister.PotentiometerVoltage, layoutVoltage, takebackVoltage);
        board.EnqueueRead(AdbDjiRegister.SteppingMotorSwingsOutCurrent, takebackCurrent);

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
