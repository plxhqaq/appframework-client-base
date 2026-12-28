// ============================================================================
//  文件：ServoPressParameterWriterTests.cs
//  说明：寄存器读写器测试：块写/回读/触发模式联动/步序 6 段写入/不自动触发。
// ============================================================================

using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressParameterWriterTests
{
    private static ServoPressStep Step(int number, int mode, int trigger, int targetPressure = 100) => new()
    {
        StepSortNumber = number,
        StepInstructioMode = mode,
        StepTriggerConditions = trigger,
        StepTargetPressure = targetPressure,
        StepPressureMin = 50,
        StepPressureMax = 150,
        StepTargetPositios = 1234,
        StepSpeedLimit = 125,
    };

    [Fact]
    public async Task WriteDeviceSettings_WritesAllDocumentedGroupsAndReadBack()
    {
        FakeServoPressTransport fake = new();
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.UpdateMaterialInspection(true, false, 3); // P5-91 = 0x03
        section.PositionCompensationEnabled = true;
        section.SetCompensationPoint(1, 1200, 25);
        section.SetCompensationPoint(10, 3000, -40);
        section.SetCalibrationPoint(0, 100, 105);
        section.SetCalibrationPoint(19, 5000, 4980);
        section.SetPressValue("G0-15", 5000);
        section.SetPressValue("G0-38", 6000);
        section.SetPressValue("P0-03", 2);

        ServoPressParameterWriter writer = new();
        ServoPressDownloadReport report = await writer.WriteDeviceSettingsAsync(fake, section);

        Assert.True(report.Succeeded, string.Join(";", report.Errors));
        Assert.True(report.Registers > 150);
        Assert.Equal(0x03, fake.GetRegister(1371));
        Assert.Equal(1, fake.GetRegister(2560));
        Assert.Equal(1200, fake.GetInt32(2561));
        Assert.Equal(25, fake.GetInt32(2563));
        Assert.Equal(3000, fake.GetInt32(2597));
        Assert.Equal(-40, fake.GetInt32(2599));
        Assert.Equal(5000, fake.GetInt32(32783)); // G0-15
        Assert.Equal(6000, fake.GetInt32(32806)); // G0-38
        Assert.Equal(2, fake.GetRegister(3));
        Assert.Equal(100, fake.GetInt32(33025));
        Assert.Equal(105, fake.GetInt32(33027));
        Assert.Equal(5000, fake.GetInt32(33101));
        Assert.Equal(4980, fake.GetInt32(33103));
        Assert.Equal(0x0A, fake.GetRegister(1368));

        // 回读：到全新 section 再比对
        ServoPressStationSection readBack = ServoPressStationSection.CreateDefault();
        IReadOnlyList<string> errors = await writer.ReadDeviceSettingsAsync(fake, readBack);
        Assert.Empty(errors);
        Assert.Equal(0x03, readBack.MaterialInspectionRaw);
        Assert.True(readBack.PositionCompensationEnabled);
        Assert.Equal((1200, 25), readBack.GetCompensationPoint(1));
        Assert.Equal((3000, -40), readBack.GetCompensationPoint(10));
        Assert.Equal((100, 105), readBack.GetCalibrationPoint(0));
        Assert.Equal((5000, 4980), readBack.GetCalibrationPoint(19));
        Assert.Equal(5000, readBack.SensorRatedPressureKg);
        Assert.Equal(6000, readBack.GlobalPressureLimitKg);
        Assert.Equal(2, readBack.EnableMode);

        IReadOnlyList<string> mismatches = await writer.VerifyDeviceSettingsAsync(fake, section);
        Assert.Empty(mismatches);
    }

    [Fact]
    public async Task WriteDeviceSettings_OnlyChangedAfterCache()
    {
        FakeServoPressTransport fake = new();
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        ServoPressParameterWriter writer = new();
        await writer.WriteDeviceSettingsAsync(fake, section);
        int firstWrites = fake.WriteBlockLog.Count;

        // 无修改再写：不应有任何块写
        await writer.WriteDeviceSettingsAsync(fake, section);
        Assert.Equal(firstWrites, fake.WriteBlockLog.Count);

        // 只改一个值：只写相关地址（G0-15 32 位块 32783..32784）
        section.SetPressValue("G0-15", 4321);
        await writer.WriteDeviceSettingsAsync(fake, section);
        Assert.Equal(firstWrites + 1, fake.WriteBlockLog.Count);
        Assert.Equal((32783, 2), (fake.WriteBlockLog[^1].Start, fake.WriteBlockLog[^1].Values.Length));
        Assert.Equal(4321, fake.GetInt32(32783));
    }

    [Fact]
    public async Task WriteDeviceSettings_AutoDisablesServoWhenSoftwareEnabled_AndRestoresAfterWrite()
    {
        FakeServoPressTransport fake = new();
        fake.SetRegister(5376, 1); // U5-00 使能中
        fake.SetRegister(3, 2);    // P0-03 软件使能模式
        fake.AfterWrite = (start, values) =>
        {
            if (start == 8453 && values.Length == 1)
            {
                fake.SetRegister(5376, values[0] == 0 ? (ushort)0 : (ushort)1);
            }
        };

        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.SetPressValue("P0-03", 2);
        section.SignalDebounceMs = 0;
        section.SignalPollIntervalMs = 20;
        ServoPressParameterWriter writer = new();
        ServoPressDownloadReport report = await writer.WriteDeviceSettingsAsync(fake, section);

        Assert.True(report.Succeeded, string.Join(";", report.Errors));
        Assert.True(report.ServoDisabledForWrite);
        Assert.True(report.ServoEnableRestored);
        Assert.Equal(1, fake.GetRegister(5376));
        ushort[] enableSequence = [.. fake.WriteBlockLog.Where(w => w.Start == 8453).Select(w => w.Values[0])];
        Assert.Equal([(ushort)0, (ushort)1], enableSequence);
        int disableIndex = fake.WriteBlockLog.FindIndex(w => w.Start == 8453 && w.Values[0] == 0);
        int firstSettingIndex = fake.WriteBlockLog.FindIndex(w => w.Start is not 8453);
        Assert.True(disableIndex >= 0 && firstSettingIndex > disableIndex);
    }

    [Fact]
    public async Task WriteDeviceSettings_BlocksWhenServoEnabledInIoMode()
    {
        FakeServoPressTransport fake = new();
        fake.SetRegister(5376, 1);
        fake.SetRegister(3, 1); // IO 使能模式，软件无法断开
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.SignalDebounceMs = 0;
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport report = await writer.WriteDeviceSettingsAsync(fake, section);

        Assert.False(report.Succeeded);
        Assert.Contains("IO 使能", report.CriticalFailure);
        Assert.Empty(fake.WriteBlockLog);
    }

    [Fact]
    public async Task WriteDeviceSettings_BlocksWhilePressIsMoving()
    {
        FakeServoPressTransport fake = new();
        fake.SetRegister(5376, 1);
        fake.SetRegister(5377, (int)ServoDriverState.ApproachingTheTargetPosition); // U5-01 运动状态
        fake.SetRegister(5395, 1 << 4); // U5-19 BUSY 位
        fake.SetRegister(3, 2);
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.SignalDebounceMs = 0;
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport report = await writer.WriteDeviceSettingsAsync(fake, section);

        Assert.False(report.Succeeded);
        Assert.Contains("禁止写入设备参数", report.CriticalFailure);
        Assert.Empty(fake.WriteBlockLog);
    }

    [Fact]
    public async Task WriteDeviceSettings_FailsWhenServoDoesNotDisableWithinTimeout()
    {
        FakeServoPressTransport fake = new();
        fake.SetRegister(5376, 1);
        fake.SetRegister(3, 2); // 软件使能，但模拟压机不响应断使能
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.EnableDisableTimeoutMs = 200;
        section.SignalDebounceMs = 0;
        section.SignalPollIntervalMs = 20;
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport report = await writer.WriteDeviceSettingsAsync(fake, section);

        Assert.False(report.Succeeded);
        Assert.Contains("等待", report.CriticalFailure);
        Assert.Single(fake.WriteBlockLog); // 只发送了断使能命令，未写参数
        Assert.Equal(8453, fake.WriteBlockLog[0].Start);
        Assert.Equal(0, fake.WriteBlockLog[0].Values[0]);
    }

    [Fact]
    public async Task WriteDeviceSettings_PowerCycleParameterRequiresRestartAndLeavesServoDisabled()
    {
        FakeServoPressTransport fake = new();
        fake.SetRegister(5376, 1);
        fake.SetRegister(3, 2);
        fake.AfterWrite = (start, values) =>
        {
            if (start == 8453 && values.Length == 1)
            {
                fake.SetRegister(5376, values[0] == 0 ? (ushort)0 : (ushort)1);
            }
        };
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.SetPressValue("P0-03", 2);
        section.SetPressValue("G0-72", 1); // 外部光栅尺计数方向改变
        section.SignalDebounceMs = 0;
        section.SignalPollIntervalMs = 20;
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport report = await writer.WriteDeviceSettingsAsync(fake, section);

        Assert.True(report.Succeeded, string.Join(";", report.Errors));
        Assert.Equal(["G0-72"], report.PowerCycleCodes);
        Assert.True(report.RequiresPowerCycle);
        Assert.True(report.ServoDisabledForWrite);
        Assert.False(report.ServoEnableRestored);
        Assert.Equal(0, fake.GetRegister(5376));
        Assert.Equal(1, fake.GetRegister(32840));
        Assert.DoesNotContain(fake.WriteBlockLog, w => w.Start == 8453 && w.Values[0] == 1);
    }

    [Fact]
    public async Task WriteSteps_DoesNotRequireServoDisabledOrSendDisableCommand()
    {
        FakeServoPressTransport fake = new();
        fake.SetRegister(5376, 1);
        fake.SetRegister(3, 1); // 使能且为 IO 模式，步序仍可直接写入
        ServoPressStationSection station = ServoPressStationSection.CreateDefault();
        ServoPressProfileSection profile = new() { Steps = [Step(1, 2, 1), Step(2, 5, 0)] };
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport report = await writer.WriteAsync(fake, station, profile);

        Assert.True(report.Succeeded, string.Join(";", report.Errors));
        Assert.DoesNotContain(fake.WriteBlockLog, w => w.Start == 8453);
        Assert.DoesNotContain(fake.ReadBlockLog, r => r.Start == 5376);
        Assert.Equal(2, fake.GetRegister(36864 + 1));
    }

    [Fact]
    public async Task WriteSteps_WritesSixDocumentedSegmentsPerStep_WithoutReservedOffsets()
    {
        FakeServoPressTransport fake = new();
        ServoPressStationSection station = ServoPressStationSection.CreateDefault();
        ServoPressProfileSection profile = new()
        {
            Steps =
            [
                Step(1, (int)ServoStepInstructionMode.PressureMode, (int)ServoStepTriggerCondition.StartSignalTrigger, 1200),
                Step(2, (int)ServoStepInstructionMode.EndToOriginal, (int)ServoStepTriggerCondition.Auto),
            ]
        };
        profile.Steps[0].StepTimeHours = 0;
        profile.Steps[0].StepTimeMinutes = 0;
        profile.Steps[0].StepTimeSeconds = 2;
        profile.Steps[0].StepTimeMilliseconds = 500;

        ServoPressParameterWriter writer = new();
        ServoPressDownloadReport report = await writer.WriteAsync(fake, station, profile);

        Assert.True(report.Succeeded, string.Join(";", report.Errors));
        Assert.Equal(2, report.Steps);
        // 软件模式默认：G0-02=1, G0-03=0
        Assert.Equal(1, fake.GetRegister(32770));
        Assert.Equal(0, fake.GetRegister(32771));
        // 绝不自动触发/清报警/使能
        Assert.DoesNotContain(fake.WriteBlockLog, w => w.Start == 8192 || w.Start == 8960 || w.Start == 8453);

        int step1 = 36864;
        Assert.Equal(1, fake.GetRegister(step1 + 0));
        Assert.Equal(2, fake.GetRegister(step1 + 1));
        Assert.Equal(1200, fake.GetInt32(step1 + 20));
        Assert.Equal(1234, fake.GetInt32(step1 + 11));
        Assert.Equal(125, fake.GetRegister(step1 + 15));
        Assert.Equal(2, fake.GetRegister(step1 + 38));
        Assert.Equal(500, fake.GetRegister(step1 + 39));
        Assert.Equal(50, fake.GetInt32(step1 + 44));
        Assert.Equal(150, fake.GetInt32(step1 + 46));
        // 步 1 各段基址：0,8,15,20,26,36；保留区不写
        var step1Writes = fake.WriteBlockLog.Where(w => w.Start >= step1 && w.Start < step1 + 50).OrderBy(w => w.Start).ToList();
        Assert.Equal([0, 8, 15, 20, 26, 36], step1Writes.Select(w => w.Start - step1).ToArray());
        Assert.Equal([3, 5, 3, 5, 1, 12], step1Writes.Select(w => w.Values.Length).ToArray());

        // 第 64 步地址公式
        ServoPressStep step64 = Step(64, (int)ServoStepInstructionMode.EndToTargetLocation, (int)ServoStepTriggerCondition.Auto);
        ServoPressProfileSection profile64 = new() { Steps = [Step(1, 2, 1), .. Enumerable.Range(2, 62).Select(n => Step(n, 1, 0)), step64] };
        // 将末尾改为 END
        profile64.Steps[^1] = step64;
        await writer.WriteAsync(fake, station, profile64);
        Assert.Contains(fake.WriteBlockLog, w => w.Start == 40014 + 0);
        Assert.Contains(fake.WriteBlockLog, w => w.Start == 40014 + 36);
        Assert.Equal(6, fake.GetRegister(40014 + 1)); // END-回到指定位置
    }

    [Fact]
    public async Task WriteProfile_TriggerModeMapsToG0_02AndG0_03()
    {
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(1, (int)ServoStepInstructionMode.PositionMode, (int)ServoStepTriggerCondition.StartSignalTrigger), Step(2, (int)ServoStepInstructionMode.EndToOriginal, 0)]
        };
        foreach ((ServoPressTriggerMode mode, int expectedG02) in new[]
        {
            (ServoPressTriggerMode.Software, 1),
            (ServoPressTriggerMode.Hybrid, 2),
            (ServoPressTriggerMode.Io, 0),
        })
        {
            FakeServoPressTransport fake = new();
            ServoPressStationSection station = ServoPressStationSection.CreateDefault();
            station.TriggerMode = mode;
            station.SetPressValue("G0-03", 1);
            await new ServoPressParameterWriter().WriteAsync(fake, station, profile);
            Assert.Equal(expectedG02, fake.GetRegister(32770));
            Assert.Equal(mode == ServoPressTriggerMode.Software ? 0 : 1, fake.GetRegister(32771));
            // 模拟硬件双 IO 配置置 1，混合/IO 下保留；软件模式下必须 0
        }
    }

    [Fact]
    public async Task WriteSteps_SecondWriteSkipsUnchangedStep()
    {
        FakeServoPressTransport fake = new();
        ServoPressStationSection station = ServoPressStationSection.CreateDefault();
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(1, 2, 1), Step(2, 5, 0)]
        };
        ServoPressParameterWriter writer = new();
        await writer.WriteAsync(fake, station, profile);
        int firstCount = fake.WriteBlockLog.Count;

        ServoPressDownloadReport second = await writer.WriteAsync(fake, station, profile);
        Assert.True(second.Succeeded);
        Assert.Equal(firstCount + 2, fake.WriteBlockLog.Count); // 仅触发模式两条写
        Assert.Equal(29 * 2, second.Skipped);
    }

    [Fact]
    public async Task ReadStep_DecodesAllDocumentedFields()
    {
        FakeServoPressTransport fake = new();
        ServoPressStep original = Step(3, (int)ServoStepInstructionMode.PressureMode, (int)ServoStepCondition());
        original.StepTimeHours = 1;
        original.StepTimeMinutes = 2;
        original.StepTimeSeconds = 3;
        original.StepTimeMilliseconds = 4;
        original.StepPidProportionalGain = 77;
        original.StepCompletionOutputSignal = 5;
        ServoPressProfileSection profile = new() { Steps = [Step(1, 2, 1), Step(2, 2, 0), original] };
        ServoPressParameterWriter writer = new();
        await writer.WriteAsync(fake, ServoPressStationSection.CreateDefault(), profile);

        ServoPressStep read = await writer.ReadStepAsync(fake, 3);
        Assert.Equal(3, read.StepSortNumber);
        Assert.Equal(original.StepInstructioMode, read.StepInstructioMode);
        Assert.Equal(original.StepTargetPressure, read.StepTargetPressure);
        Assert.Equal(original.StepTargetPositios, read.StepTargetPositios);
        Assert.Equal(1234, read.StepTargetPositios);
        Assert.Equal(125, read.StepSpeedLimit);
        Assert.Equal(77, read.StepPidProportionalGain);
        Assert.Equal(5, read.StepCompletionOutputSignal);
        Assert.Equal(1, read.StepTimeHours);
        Assert.Equal(2, read.StepTimeMinutes);
        Assert.Equal(3, read.StepTimeSeconds);
        Assert.Equal(4, read.StepTimeMilliseconds);
        Assert.Equal(50, read.StepPressureMin);
        Assert.Equal(150, read.StepPressureMax);
    }

    private static int ServoStepCondition() => (int)ServoStepCompletionCondition.ReachTheTargetPosition;

    [Fact]
    public async Task VerifySteps_ReportsMismatch()
    {
        FakeServoPressTransport fake = new();
        ServoPressStationSection station = ServoPressStationSection.CreateDefault();
        ServoPressProfileSection profile = new() { Steps = [Step(1, 2, 1), Step(2, 5, 0)] };
        ServoPressParameterWriter writer = new();
        await writer.WriteAsync(fake, station, profile);
        Assert.Empty(await writer.VerifyStepsAsync(fake, profile));
        profile.Steps[0].StepTargetPressure = 999;
        IReadOnlyList<string> mismatches = await writer.VerifyStepsAsync(fake, profile);
        Assert.Contains(mismatches, m => m.Contains("目标压力", StringComparison.Ordinal));
    }
}
