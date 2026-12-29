// ============================================================================
//  文件：ServoPressUnitsAndSamplerTests.cs
//  说明：单位换算（kg/N/自定义）、块解码（20/6/47 寄存器）与采样器行为断言。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressUnitsAndSamplerTests
{
    [Fact]
    public void UnitConverter_KgNewtonCustom()
    {
        ServoPressUnitConverter kg = ServoPressUnitConverter.Create(ServoPressureUnitMode.Kilogram, null, 1, 2);
        Assert.Equal(1000, kg.FromKg(1000));
        Assert.Equal(1000, kg.ToKg(1000));
        Assert.Equal("kg", kg.UnitName);

        ServoPressUnitConverter n = ServoPressUnitConverter.Create(ServoPressureUnitMode.Newton, "", 1, 2);
        Assert.Equal("N", n.UnitName);
        Assert.Equal(9.80665, n.FromKg(1), 6);
        Assert.Equal(9806.65, n.FromKg(1000), 3);
        Assert.Equal(1000, n.ToKg(9806.65), 6);
        Assert.Equal("9806.65", n.FormatFromKg(1000));

        ServoPressUnitConverter custom = ServoPressUnitConverter.Create(ServoPressureUnitMode.Custom, "kN", 0.00980665, 4);
        Assert.Equal("kN", custom.UnitName);
        Assert.Equal(9.80665, custom.FromKg(1000), 4);
        Assert.Equal(1000, custom.ToKg(9.80665), 4);
        Assert.Equal(1500, ServoPressUnitConverter.ToPressIntegerKg(custom.ToKg(custom.FromKg(1500))));
        Assert.True(custom.TryParsePressKg("9.8067", out int parsed));
        Assert.Equal(1000, parsed);
        Assert.False(custom.TryParsePressKg("abc", out _));
    }

    [Fact]
    public void StepDefaultsAndEngineeringHelpers()
    {
        ServoPressStep step = new();
        Assert.Equal(100, step.StepSpeedLimit);
        Assert.Equal(50, step.StepAccelerationTime);
        Assert.Equal(50, step.StepDecelerationTime);
        Assert.Equal(50, step.StepPidProportionalGain);
        Assert.Equal(50, step.StepPidIntegralGain);
        Assert.Equal(0, step.StepPidDifferentialGain);
        Assert.Equal(100, step.StepPidCoefficient);
        Assert.Equal(1, step.StepLightCurtainSignalEnable);
        Assert.Equal(0, step.StepPositiosMin);
        Assert.Equal(999999, step.StepPositiosMax);
        Assert.Equal(-10, step.StepPressureMin);
        Assert.Equal(999999, step.StepPressureMax);
        Assert.False(step.HasPositionJudge);
        Assert.False(step.HasPressureJudge);

        step.StepTargetPositios = 1234;
        step.StepSpeedLimit = 125;
        Assert.Equal(12.34, step.TargetPositionMm, 2);
        Assert.Equal(12.5, step.SpeedMmPerSec, 2);
    }

    [Fact]
    public void StepTimeDisplay_FormatsIntuitively()
    {
        ServoPressStep step = new() { StepTimeSeconds = 10 };
        Assert.Equal(10_000, step.TimeTotalMs);
        Assert.Equal("10 s", step.TimeDisplayText);

        Assert.Equal("0 s", ServoPressStep.FormatTimeDisplay(0));
        Assert.Equal("0.1 s", ServoPressStep.FormatTimeDisplay(100));
        Assert.Equal("12.5 s", ServoPressStep.FormatTimeDisplay(12_500));
        Assert.Equal("99.9 s", ServoPressStep.FormatTimeDisplay(99_900));
        Assert.Equal("100 s", ServoPressStep.FormatTimeDisplay(100_000));
        Assert.Equal("599.9 s", ServoPressStep.FormatTimeDisplay(599_900));
        Assert.Equal("10:00", ServoPressStep.FormatTimeDisplay(600_000));
        Assert.Equal("10:50", ServoPressStep.FormatTimeDisplay(650_000));
        Assert.Equal("1:00:00", ServoPressStep.FormatTimeDisplay(3_600_000));
        Assert.Equal("1:01:01", ServoPressStep.FormatTimeDisplay(3_661_000));

        ServoPressStep longHold = new()
        {
            StepTimeHours = 1,
            StepTimeMinutes = 2,
            StepTimeSeconds = 3,
            StepTimeMilliseconds = 456,
        };
        Assert.Equal(3_723_456, longHold.TimeTotalMs);
        Assert.Equal("1:02:03", longHold.TimeDisplayText);
    }

    [Fact]
    public void DecodeSnapshotBlock_Uses10mmAndKgScalesAndCorrectBits()
    {
        ushort[] regs = new ushort[20];
        regs[0] = 1;      // enable
        regs[1] = 13;     // state constant pressure down
        regs[2] = 2;      // current step
        regs[3] = 1;      // window
        regs[4] = 0;      // ng code
        regs[5] = (ushort)(1234 & 0xFFFF); regs[6] = (ushort)(1234 >> 16); // 12.34mm
        regs[7] = unchecked((ushort)(short)-150); regs[8] = 0xFFFF; // -150kg (int32 low/high)
        regs[9] = unchecked((ushort)(short)5000); // 5000mV
        regs[10] = unchecked((ushort)(short)123); // 12.3mm/s
        regs[11] = 0; regs[12] = 0;
        regs[13] = 0; regs[14] = 0;
        regs[15] = 0b0000_0010_0000_0100;
        regs[16] = 0b0000_0001;
        regs[17] = (1 << 1) | (1 << 9) | (1 << 13);
        regs[18] = 0;
        regs[19] = (1 << 1) | (1 << 2) | (1 << 4) | (1 << 10);

        ServoPressSnapshot s = ServoPressSampler.DecodeSnapshotBlock(regs);

        Assert.Equal(1, s.EnableState);
        Assert.Equal(13, s.State);
        Assert.Equal(2, s.CurrentStep);
        Assert.Equal(12.34, s.PositionMm, 2);
        Assert.Equal(-150.0, s.PressureKg, 3);
        Assert.Equal(5000, s.VoltageMv);
        Assert.Equal(12.3, s.SpeedMmPerSec, 2);
        Assert.True(s.IsStartInput);
        Assert.True(s.IsOriginInput);
        Assert.True(s.IsMaterialInspectionInput);
        Assert.False(s.IsJogDownInput);
        Assert.True(s.IsActionComplete);
        Assert.True(s.IsOkSignal);
        Assert.True(s.IsBusy);
        Assert.True(s.IsReady);
        Assert.False(s.IsNgSignal);
    }

    [Fact]
    public void DecodeRasterPulse_CombinesLittleEndianInt64Words()
    {
        // U5-90..93 int64：低字在前，字0/1=低 32 位，字2/3=高 32 位
        Assert.Equal(34400L, ServoPressSampler.DecodeRasterPulse([34400, 0, 0, 0]));
        Assert.Equal((1L << 32) + 1, ServoPressSampler.DecodeRasterPulse([1, 0, 1, 0]));
        Assert.Equal(-1L, ServoPressSampler.DecodeRasterPulse([ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue]));
        Assert.Throws<ArgumentException>(() => ServoPressSampler.DecodeRasterPulse([1, 0, 1]));
    }

    [Fact]
    public void ApplyResultBlock_DecodesSteadyValuesTimesAndBitmaps()
    {
        ushort[] regs = new ushort[47];
        // U5-20 end pos 1200(12.00mm), U5-22 end pressure 1400, U5-24 max pos 1250, U5-26 max pressure 1500
        SetInt32(regs, 0, 1200);
        SetInt32(regs, 2, 1400);
        SetInt32(regs, 4, 1250);
        SetInt32(regs, 6, 1500);
        regs[8] = unchecked((ushort)(short)25); // peak torque 25%
        regs[9] = 0; regs[10] = 0; regs[11] = 3; regs[12] = 250; // task 3250ms
        SetInt32(regs, 13, 1180);
        SetInt32(regs, 15, 1350);
        SetInt32(regs, 17, 1250);
        SetInt32(regs, 19, 1500);
        regs[21] = 20;
        regs[22] = 0; regs[23] = 0; regs[24] = 2; regs[25] = 0;
        regs[26] = 0; regs[27] = 0; regs[28] = 1; regs[29] = 0;
        regs[30] = 0; // curve signal 0
        for (int i = 0; i < 10; i++) regs[31 + i] = (ushort)(i == 0 ? 0 : i);
        regs[41] = 0x0005; // steps 1 & 3 complete
        regs[42] = 0x0000;
        regs[43] = 0x0001; // step 49? bit 32 => step 33
        regs[44] = 0;
        regs[45] = 1; // software enable
        regs[46] = 1; // downstroke curve

        ServoPressSnapshot s = ServoPressSampler.ApplyResultBlock(ServoPressSnapshot.Empty, regs);

        Assert.True(s.ResultBlockFresh);
        Assert.Equal(12.0, s.EndPositionMm, 2);
        Assert.Equal(1400.0, s.EndPressureKg, 3);
        Assert.Equal(12.5, s.MaxPositionMm, 2);
        Assert.Equal(1500.0, s.MaxPressureKg, 3);
        Assert.Equal(25, s.PeakTorquePercent);
        Assert.Equal(3250, s.TaskDurationMs);
        Assert.Equal(1350.0, s.StepEndPressureKg);
        Assert.Equal(1500.0, s.StepMaxPressureKg);
        Assert.Equal(20, s.StepPeakTorquePercent);
        Assert.Equal(2000, s.StepDurationMs);
        Assert.Equal(1000, s.StepRemainingMs);
        Assert.Equal(0, s.CurveCaptureSignal);
        Assert.Equal(1, s.SoftwareEnableState);
        Assert.Equal(1, s.CurveCaptureDownSignal);
        Assert.True(s.IsStepComplete(1));
        Assert.True(s.IsStepComplete(3));
        Assert.False(s.IsStepComplete(2));
        Assert.True(s.IsStepComplete(33));
    }

    [Fact]
    public async Task Sampler_BlockPolling_ReadsExpectedBlocksAndBuffersCurve()
    {
        FakeServoPressTransport fake = new();
        ushort[] snap = new ushort[20];
        snap[1] = 13; snap[2] = 1;
        SetInt32(snap, 5, 1000);   // 10.00mm
        SetInt32(snap, 7, 500);    // 500kg
        snap[10] = 100;            // 10.0mm/s
        fake.WithRegisters(5376, snap);
        fake.WithRegisters(5466, 34400, 0, 0, 0); // U5-90..93 光栅脉冲 = 34400
        ServoPressSampler sampler = new();
        sampler.Reset(1000);
        sampler.BeginCapture();

        ServoPressSnapshot s1 = await sampler.PollSnapshotAsync(fake);
        Assert.Equal(10.0, s1.PositionMm, 2);
        Assert.Equal(500.0, s1.PressureKg, 3);
        Assert.Equal(34400L, s1.RasterPulse);
        // 一轮快照 = 块 A + 光栅脉冲补读，共两笔事务
        Assert.Equal(2, fake.ReadBlockLog.Count);
        Assert.Equal((5376, 20), fake.ReadBlockLog[0]);
        Assert.Equal((5466, 4), fake.ReadBlockLog[1]);

        // 曲线微块 5381..5386: position 1001(10.01mm), pressure 510, voltage 5000, speed 101
        SetInt32(fake.Registers, 5381, 1001);
        SetInt32(fake.Registers, 5383, 510);
        fake.Registers[5385] = 5000;
        fake.Registers[5386] = 101;
        await sampler.PollCurveAsync(fake);
        Assert.Equal((5381, 6), fake.ReadBlockLog[^1]);

        (double[] x, double[] y) = sampler.GetCurveSnapshot();
        Assert.Equal(2, x.Length);
        Assert.Equal(10.0, x[0], 2);
        Assert.Equal(10.01, x[1], 2);
        Assert.Equal(510.0, y[1], 3);
        CurveData curve = sampler.GetCurveData();
        Assert.Equal(2, curve.Count);
        Assert.Equal(10.01, curve.X[1], 2);
        Assert.Equal(510.0, curve.Y[1], 3);
        Assert.NotNull(curve.Time);

        // 结果块 5396..5442
        ushort[] result = new ushort[47];
        SetInt32(result, 6, 777);
        SetInt32(result, 2, 700);
        result[30] = 0;
        fake.WithRegisters(5396, result);
        ServoPressSnapshot s2 = await sampler.PollResultAsync(fake);
        Assert.Equal((5396, 47), fake.ReadBlockLog[^1]);
        Assert.True(s2.ResultBlockFresh);
        Assert.Equal(777.0, s2.MaxPressureKg, 3);
        Assert.Equal(700.0, s2.EndPressureKg, 3);
        Assert.Single(sampler.StepSamples);
        Assert.Equal(1, sampler.StepSamples[0].StepNumber);
        Assert.Equal(2, sampler.StepSamples[0].SampleCount);
    }

    private static void SetInt32(ushort[] regs, int offset, int value)
    {
        uint raw = unchecked((uint)value);
        regs[offset] = (ushort)(raw & 0xFFFF);
        regs[offset + 1] = (ushort)(raw >> 16);
    }

    private static void SetInt32(Dictionary<int, ushort> regs, int address, int value)
    {
        uint raw = unchecked((uint)value);
        regs[address] = (ushort)(raw & 0xFFFF);
        regs[address + 1] = (ushort)(raw >> 16);
    }

}
