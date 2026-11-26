// ============================================================================
//  文件：ServoPressParameterWriterTests.cs
//  说明：参数下发器断言（实施计划 §8.1「参数下发变更检测与跳过逻辑」）。
//        下发器是「工位设置段 + 档案步序 → PLC 寄存器」的唯一出口，靠「值未变则跳过」
//        把 64 步 × 23 字段（约 1500 个寄存器）的稳态下发压到接近零写入。
//        这里用假 PLC 记录 (地址, 值) 锁定：步序 H 区地址与 32 位值不被裁剪、
//        关键命令（清报警/使能/运行触发）不受变更检测抑制、二次下发跳过命中、
//        单点写失败不中断且关键失败上报、校正/补偿点列表被规整。
// ============================================================================

using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary><see cref="ServoPressParameterWriter"/> 的下发内容与变更检测断言。</summary>
public sealed class ServoPressParameterWriterTests
{
    /// <summary>测试用设置段：默认关闭清报警脉冲，避免每次下发等待 100ms</summary>
    private static ServoPressStationSection Station() => new() { ClearAlarmOnStart = false };

    private static ServoPressStep Step(int number, int targetPosition, int pressureMax = 999999) => new()
    {
        StepSortNumber = number,
        StepName = $"步序{number}",
        StepTriggerConditions = 1,
        StepInstructioMode = 1,
        StepTargetPositios = targetPosition,
        StepPressureMax = pressureMax,
    };

    [Fact]
    public async Task WriteAsync_WritesStepsToHRegion_AndCriticalCommands()
    {
        ServoPressStationSection station = Station();
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(1, 123456), Step(2, 654321)],
        };
        FakePlcClient plc = new();

        ServoPressDownloadReport report = await new ServoPressParameterWriter()
            .WriteAsync(plc, station, profile);

        Assert.True(report.Succeeded);
        Assert.Equal(2, report.Steps);
        Assert.Empty(report.Errors);

        // 步序 H 区：第 1 步基址 36864、目标位置在 +11/+12（32 位，按 int 写）
        Assert.Equal(1, plc.Written["36864"]);            // StepTriggerConditions
        Assert.Equal(123456, plc.Written["36875"]);       // StepTargetPositios
        Assert.Equal(999999, plc.Written["36910"]);       // 第 1 步 StepPressureMax（+46）

        // 第 2 步基址 = 36864 + 50
        Assert.Equal(1, plc.Written["36914"]);
        Assert.Equal(654321, plc.Written["36925"]);

        // 关键命令：伺服使能 + F3-00 运行触发，值必须为 1
        Assert.Equal(1, plc.Written["1300"]);
        Assert.Equal(1, plc.Written["8960"]);
    }

    [Fact]
    public async Task WriteAsync_SecondRun_SkipsUnchangedRegisters()
    {
        ServoPressStationSection station = Station();
        ServoPressProfileSection profile = new() { Steps = [Step(1, 123456), Step(2, 654321)] };
        FakePlcClient plc = new();
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport first = await writer.WriteAsync(plc, station, profile);
        int writesAfterFirst = plc.WriteCount;

        ServoPressDownloadReport second = await writer.WriteAsync(plc, station, profile);
        int writesAfterSecond = plc.WriteCount;

        // 稳态：除「清报警/使能/运行触发」这 2 条关键命令外全部命中缓存跳过
        Assert.True(second.Skipped > first.Skipped);
        Assert.True(second.Registers < first.Registers);
        Assert.Equal(2, second.Registers);
        Assert.Equal(2, plc.WriteCount - writesAfterFirst);

        // 第三次与第二次一致（缓存已稳定，无需再写参数）
        ServoPressDownloadReport third = await writer.WriteAsync(plc, station, profile);
        Assert.Equal(second.Registers, third.Registers);
        Assert.Equal(second.Skipped, third.Skipped);
        Assert.Equal(writesAfterSecond + 2, plc.WriteCount);
    }

    [Fact]
    public async Task WriteAsync_ResetCache_ForcesFullRewrite()
    {
        ServoPressStationSection station = Station();
        ServoPressProfileSection profile = new() { Steps = [Step(1, 100)] };
        FakePlcClient plc = new();
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport first = await writer.WriteAsync(plc, station, profile);
        writer.ResetCache();   // PLC 重启/换机/现场手改后强制全量
        ServoPressDownloadReport afterReset = await writer.WriteAsync(plc, station, profile);

        Assert.Equal(first.Registers, afterReset.Registers);
        Assert.Equal(first.Skipped, afterReset.Skipped);
    }

    [Fact]
    public async Task WriteAsync_ChangedStationValue_WritesOnlyThatRegister()
    {
        ServoPressStationSection station = Station();
        FakePlcClient plc = new();
        ServoPressParameterWriter writer = new();

        await writer.WriteAsync(plc, station, null);
        int before = plc.WriteCount;

        station.SensorPressureRating = 2000;   // G0-15 → 32783
        ServoPressDownloadReport report = await writer.WriteAsync(plc, station, null);

        Assert.Equal(3, plc.WriteCount - before);   // 该项 + 使能 + 运行触发
        Assert.Equal(2000, plc.Written["32783"]);
        Assert.Equal(3, report.Registers);
    }

    [Fact]
    public async Task WriteAsync_PanelTrigger_WritesP5_80InsteadOfF3_00()
    {
        ServoPressStationSection station = Station();
        station.RunTriggerSource = ServoRunTriggerSource.PanelP5;
        FakePlcClient plc = new();

        await new ServoPressParameterWriter().WriteAsync(plc, station, null);

        Assert.Equal(1, plc.Written["1360"]);              // P5-80 面板启动
        Assert.False(plc.Written.ContainsKey("8960"));     // 不再写 F3-00
    }

    [Fact]
    public async Task WriteAsync_ClearAlarmEnabled_PulsesAlarmClearRegister()
    {
        ServoPressStationSection station = new() { AlarmClearPulseMs = 20 };
        FakePlcClient plc = new();

        await new ServoPressParameterWriter().WriteAsync(plc, station, null);

        // 8192 先置 1 再回 0（脉冲）；两次写入不得被变更检测吞掉
        var pulses = plc.WriteLog.Where(entry => entry.Address == "8192").ToArray();

        Assert.Equal(2, pulses.Length);
        Assert.Equal(1, pulses[0].Value);
        Assert.Equal(0, pulses[1].Value);
    }

    [Fact]
    public async Task WriteAsync_WithoutProfile_WritesNoStepRegisters()
    {
        FakePlcClient plc = new();

        ServoPressDownloadReport report = await new ServoPressParameterWriter()
            .WriteAsync(plc, Station(), null);

        Assert.Equal(0, report.Steps);
        Assert.True(report.Succeeded);
        Assert.False(plc.Written.ContainsKey("36864"));
    }

    [Fact]
    public async Task WriteAsync_FailedWrites_RecordsErrorsAndCriticalFailure_ButKeepsGoing()
    {
        FakePlcClient plc = new() { FailWrites = true };

        ServoPressDownloadReport report = await new ServoPressParameterWriter()
            .WriteAsync(plc, Station(), new ServoPressProfileSection { Steps = [Step(1, 100)] });

        Assert.False(report.Succeeded);                 // 关键项（使能/触发）失败 → 下发失败
        Assert.NotNull(report.CriticalFailure);
        Assert.NotEmpty(report.Errors);                 // 逐项错误留痕，便于现场定位
        Assert.Equal(0, report.Registers);
    }

    [Fact]
    public async Task WriteAsync_NormalizesCalibrationAndCompensationPointLists()
    {
        ServoPressStationSection station = Station();
        station.CalibrationPoints = [];                 // 欠补 → 规整到 20 点
        station.CalibrationEnabled = true;
        station.CompensationPoints = [];                // 欠补 → 规整到 10 点
        station.CompensationEnabled = true;
        FakePlcClient plc = new();

        await new ServoPressParameterWriter().WriteAsync(plc, station, null);

        Assert.Equal(20, station.CalibrationPoints.Count);
        Assert.Equal(10, station.CompensationPoints.Count);

        // 校正/补偿使能 + 首末点寄存器确实被写入
        Assert.Equal(1, plc.Written["33024"]);
        Assert.True(plc.Written.ContainsKey("33025"));
        Assert.True(plc.Written.ContainsKey("33104"));
        Assert.Equal(1, plc.Written["2560"]);
        Assert.True(plc.Written.ContainsKey("2561"));
        Assert.True(plc.Written.ContainsKey("2580"));
    }

    [Fact]
    public async Task WriteAsync_ReportsProgress_UpToOneHundredPercent()
    {
        ServoPressProfileSection profile = new() { Steps = [Step(1, 100), Step(2, 200)] };
        List<ServoPressDownloadProgress> reports = [];

        await new ServoPressParameterWriter().WriteAsync(
            new FakePlcClient(),
            Station(),
            profile,
            new Progress<ServoPressDownloadProgress>(reports.Add));

        Assert.NotEmpty(reports);
        ServoPressDownloadProgress last = reports[^1];
        Assert.Equal(last.Total, last.Completed);
        Assert.Equal(100, last.Percent);
        Assert.Equal(12, last.Total);   // 8 个固定阶段 + 2 步 + 使能 + 运行触发
    }

    [Fact]
    public async Task WriteAsync_ReportsStepsInReportAndKeepsLastReport()
    {
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(3, 300), Step(1, 100), Step(2, 200)],   // 乱序输入
        };
        ServoPressParameterWriter writer = new();

        ServoPressDownloadReport report = await writer.WriteAsync(new FakePlcClient(), Station(), profile);

        Assert.Equal(3, report.Steps);
        Assert.Same(report, writer.LastReport);
    }
}
