// ============================================================================
//  文件：ServoPressRegisterCatalogTests.cs
//  说明：寄存器单一事实源断言（地址/宽度/默认值/缩放/审计补充项/步序模板）。
// ============================================================================

using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressRegisterCatalogTests
{
    private static ServoPressRegisterDescriptor D(string code) =>
        ServoPressRegisterCatalog.Find(code) ?? throw new Xunit.Sdk.XunitException($"missing {code}");

    [Theory]
    [InlineData("P0-03", 3, 1, 1L, 0L, 3L)]
    [InlineData("P0-04", 4, 1, 15L, 0L, 63L)]
    [InlineData("P0-05", 5, 1, 0L, 0L, 1L)]
    [InlineData("P0-33", 33, 1, 0L, 0L, 65535L)]
    [InlineData("P9-13", 2317, 1, 100L, 1L, 65535L)]
    [InlineData("G0-02", 32770, 1, 2L, 0L, 15L)]
    [InlineData("G0-03", 32771, 1, 0L, 0L, 1L)]
    [InlineData("G0-05", 32773, 1, 0L, 0L, 1L)]
    [InlineData("G0-10", 32778, 1, 10L, 1L, 65535L)]
    [InlineData("G0-11", 32779, 1, 1L, 1L, 65535L)]
    [InlineData("G0-12", 32780, 1, 1L, 1L, 65535L)]
    [InlineData("G0-13", 32781, 1, 0L, -10000L, 10000L)]
    [InlineData("G0-14", 32782, 1, 10000L, -10000L, 10000L)]
    [InlineData("G0-15", 32783, 2, 5000L, 0L, 2147483647L)]
    [InlineData("G0-17", 32785, 1, 0L, -10000L, 10000L)]
    [InlineData("G0-28", 32796, 1, 1L, 0L, 15L)]
    [InlineData("G0-32", 32800, 1, 250L, 1L, 65535L)]
    [InlineData("G0-38", 32806, 2, 999999L, 0L, 2147483647L)]
    [InlineData("G0-40", 32808, 1, 100L, 1L, 300L)]
    [InlineData("G0-41", 32809, 1, 100L, 1L, 65535L)]
    [InlineData("G0-50", 32818, 1, 2L, 0L, 2L)]
    [InlineData("G0-51", 32819, 2, 0L, -2147483648L, 0L)]
    [InlineData("G0-53", 32821, 2, 0L, 0L, 2147483647L)]
    [InlineData("G0-57", 32825, 1, 0L, 0L, 15L)]
    [InlineData("G0-58", 32826, 1, 2L, 0L, 15L)]
    [InlineData("G0-59", 32827, 1, 0L, 0L, 15L)]
    [InlineData("G0-60", 32828, 1, 0L, 0L, 15L)]
    [InlineData("G0-70", 32838, 1, 0L, 0L, 1L)]
    [InlineData("G0-73", 32841, 1, 100L, 0L, 65535L)]
    [InlineData("G0-79", 32847, 1, 100L, 1L, 65535L)]
    [InlineData("G0-80", 32848, 1, 20L, 0L, 65535L)]
    public void SystemDescriptors_Match250901Table(string code, int address, int regs, long def, long min, long max)
    {
        ServoPressRegisterDescriptor d = D(code);
        Assert.Equal(address, d.Address);
        Assert.Equal(regs, d.RegisterCount);
        Assert.Equal(def, d.DefaultValue);
        Assert.Equal(min, d.MinValue);
        Assert.Equal(max, d.MaxValue);
    }

    [Theory]
    [InlineData("P5-20", 1300, 0x01)]
    [InlineData("P5-24", 1304, 0x00)]
    [InlineData("P5-47", 1327, 0x02)]
    [InlineData("P5-80", 1360, 0x02)]
    [InlineData("P5-85", 1365, 0x07)]
    [InlineData("P5-88", 1368, 0x0A)]
    [InlineData("P5-90", 1370, 0x0C)]
    [InlineData("P5-91", 1371, 0x00)]
    [InlineData("P5-100", 1380, 0x03)]
    [InlineData("P5-101", 1381, 0x04)]
    [InlineData("P5-102", 1382, 0x05)]
    [InlineData("P5-108", 1388, 0x06)]
    public void IoDescriptors_MatchTableAndMaterialInspectionIncluded(string code, int address, long def)
    {
        ServoPressRegisterDescriptor d = D(code);
        Assert.Equal(address, d.Address);
        Assert.Equal(1, d.RegisterCount);
        Assert.Equal(def, d.DefaultValue);
        Assert.Equal(ServoPressSettingValueKind.Hex16, d.ValueKind);
        Assert.Equal(ServoPressSettingCategory.IoMapping, d.Category);
    }

    [Fact]
    public void PositionCompensationDescriptors_MatchAuditAddresses()
    {
        Assert.Equal((ushort)2560, D("PA-00").Address);
        Assert.Equal(ServoPressSettingCategory.CompensationMaterial, D("PA-00").Category);

        for (int i = 1; i <= 10; i++)
        {
            ServoPressRegisterDescriptor threshold = D($"PA-{4 * i - 3:00}");
            ServoPressRegisterDescriptor value = D($"PA-{4 * i - 1:00}");
            Assert.Equal(2561 + (i - 1) * 4, threshold.Address);
            Assert.Equal(2, threshold.RegisterCount);
            Assert.Equal(ServoPressSettingValueKind.Signed32, threshold.ValueKind);
            Assert.Equal("kgf", threshold.Unit);
            Assert.Equal(2563 + (i - 1) * 4, value.Address);
            Assert.Equal(2, value.RegisterCount);
            Assert.Equal(0.01, value.Scale);
            Assert.Equal("mm", value.Unit);
        }
    }

    [Fact]
    public void CalibrationDescriptors_Match20PointsOfInt32Pair()
    {
        Assert.Equal((ushort)33024, D("G1-00").Address);
        Assert.Equal(33025, D("G1-01").Address);
        Assert.Equal(2, D("G1-01").RegisterCount);
        Assert.Equal(ServoPressSettingValueKind.Signed32, D("G1-01").ValueKind);
        Assert.Equal(33027, D("G1-03").Address);
        // 第 20 点：设定 33025+19*4=33101，实测 33103
        Assert.Equal(33101, D("G1-77").Address);
        Assert.Equal(33103, D("G1-79").Address);
        Assert.Equal(20, ServoPressRegisterCatalog.ByCategory(ServoPressSettingCategory.Calibration).Count(d => d.Code != "G1-00") / 2);
    }

    [Fact]
    public void StepTemplate_Has23Fields29RegistersAndSixSegmentsSumTo29()
    {
        Assert.Equal(23, ServoPressRegisterCatalog.StepFields.Count);
        Assert.Equal(29, ServoPressRegisterCatalog.StepFields.Sum(f => f.RegisterCount));
        Assert.Equal(29, ServoPressRegisterCatalog.StepWriteSegments.Sum(s => s.Length));
        Assert.Equal(29, ServoPressRegisterCatalog.StepWriteRegisterCount);

        // 保留位不得落在合并段中
        int[] reserved = [3, 4, 5, 6, 7, 13, 14, 18, 19, 25, 27, 28, 29, 30, 31, 32, 33, 34, 35, 48, 49];
        foreach ((int offset, int length) in ServoPressRegisterCatalog.StepWriteSegments)
        {
            foreach (int r in reserved)
            {
                Assert.False(r >= offset && r < offset + length, $"保留偏移 {r} 被合并段 [{offset},{offset + length}) 覆盖");
            }
        }
    }

    [Fact]
    public void StepTemplate_DefaultsMatchTable()
    {
        Assert.Equal(1, ServoPressRegisterCatalog.FindStepField(9)!.DefaultValue);   // 光幕
        Assert.Equal(100, ServoPressRegisterCatalog.FindStepField(15)!.DefaultValue); // 速度 0.1mm/s
        Assert.Equal(50, ServoPressRegisterCatalog.FindStepField(16)!.DefaultValue);
        Assert.Equal(50, ServoPressRegisterCatalog.FindStepField(17)!.DefaultValue);
        Assert.Equal(50, ServoPressRegisterCatalog.FindStepField(22)!.DefaultValue);
        Assert.Equal(50, ServoPressRegisterCatalog.FindStepField(23)!.DefaultValue);
        Assert.Equal(0, ServoPressRegisterCatalog.FindStepField(24)!.DefaultValue);
        Assert.Equal(100, ServoPressRegisterCatalog.FindStepField(26)!.DefaultValue);
        Assert.Equal(-10, ServoPressRegisterCatalog.FindStepField(44)!.DefaultValue);
        Assert.Equal(999999, ServoPressRegisterCatalog.FindStepField(46)!.DefaultValue);
        Assert.Equal(0.01, ServoPressRegisterCatalog.FindStepField(11)!.Scale);
        Assert.Equal(0.1, ServoPressRegisterCatalog.FindStepField(15)!.Scale);
    }

    [Fact]
    public void StepAddresses_64StepsConfirmed()
    {
        Assert.Equal(36864, ServoPressPlcAddresses.StepBaseAddress(1));
        Assert.Equal(36914, ServoPressPlcAddresses.StepBaseAddress(2));
        Assert.Equal(40014, ServoPressPlcAddresses.StepBaseAddress(64));
        Assert.Equal(40060, ServoPressPlcAddresses.StepAddress(64, 46));
        Assert.Equal(40063, ServoPressPlcAddresses.StepBaseAddress(64) + 49);
        Assert.Equal("9216", ServoPressPlcAddresses.SingleStepTrigger(1));
        Assert.Equal("9279", ServoPressPlcAddresses.SingleStepTrigger(64));
    }

    [Fact]
    public void WriteSafetyPolicy_MarksDeviceParametersAndPowerCycleParameters()
    {
        Assert.True(ServoPressRegisterCatalog.RequiresServoDisabledForWrite("G0-15"));
        Assert.True(ServoPressRegisterCatalog.RequiresServoDisabledForWrite("P5-91"));
        Assert.False(ServoPressRegisterCatalog.RequiresServoDisabledForWrite("H+00")); // 步序字段不是设备设置项
        Assert.True(ServoPressRegisterCatalog.RequiresPowerCycle("P0-05"));
        Assert.True(ServoPressRegisterCatalog.RequiresPowerCycle("G0-72"));
        Assert.False(ServoPressRegisterCatalog.RequiresPowerCycle("G0-15"));
        Assert.False(ServoPressRegisterCatalog.RequiresPowerCycle("G0-71"));
    }

    [Fact]
    public void SectionDefaults_MaterialEncodingAndCompensationHelpersWork()
    {
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        Assert.Equal(2, section.SchemaVersion);
        Assert.Equal(50, 1000 / section.SignalPollIntervalMs);
        Assert.Equal(100, section.CurveSampleRateHz);
        Assert.Equal(500, section.ResultSettleMs);
        Assert.Equal(5000, section.ResultSettleTimeoutMs);
        Assert.Equal(100, section.SignalDebounceMs);
        Assert.Equal(100, section.TriggerDebounceMs);
        Assert.Equal(2000, section.EnableDisableTimeoutMs);
        Assert.Equal(ServoPressSecondTriggerSource.FunctionalInput, section.SecondTriggerSource);
        Assert.Equal(9, section.SecondTriggerFunctionalBit);

        Assert.False(section.MaterialInspectionEnabled);
        Assert.Equal(0, section.MaterialInspectionRaw);
        section.UpdateMaterialInspection(true, false, 3);
        Assert.Equal(0x03, section.MaterialInspectionRaw);
        Assert.True(section.MaterialInspectionEnabled);
        section.MaterialInspectionReverse = true;
        Assert.Equal(0x13, section.MaterialInspectionRaw);
        section.MaterialInspectionTerminal = 5;
        Assert.Equal(0x15, section.MaterialInspectionRaw);
        section.MaterialInspectionEnabled = false;
        Assert.Equal(0x00, section.MaterialInspectionRaw);

        section.PositionCompensationEnabled = true;
        section.SetCompensationPoint(1, 1200, 25); // 1200kgf, 0.25mm
        section.SetCompensationPoint(10, 3000, -40);
        Assert.Equal((1200, 25), section.GetCompensationPoint(1));
        Assert.Equal((3000, -40), section.GetCompensationPoint(10));
        Assert.Equal(1200, section.GetPressInt("PA-01"));
        Assert.Equal(25, section.GetPressInt("PA-03"));
        Assert.Equal(3000, section.GetPressInt("PA-37"));
        Assert.Equal(-40, section.GetPressInt("PA-39"));

        section.SetCalibrationPoint(0, 100, 105);
        section.SetCalibrationPoint(19, 5000, 4980);
        Assert.Equal((100, 105), section.GetCalibrationPoint(0));
        Assert.Equal((5000, 4980), section.GetCalibrationPoint(19));
        Assert.Empty(section.Validate());
    }

    [Fact]
    public void IoMappingCodec_RoundTrips()
    {
        Assert.Equal(ServoPressStationSection.IoMappingMode.Disabled, ServoPressStationSection.DecodeIoMapping(0x00).Mode);
        Assert.Equal(ServoPressStationSection.IoMappingMode.Always, ServoPressStationSection.DecodeIoMapping(0x10).Mode);
        Assert.Equal((ServoPressStationSection.IoMappingMode.Positive, 3), ServoPressStationSection.DecodeIoMapping(0x03));
        Assert.Equal((ServoPressStationSection.IoMappingMode.Negative, 10), ServoPressStationSection.DecodeIoMapping(0x1A));
        Assert.Equal(0x03, ServoPressStationSection.EncodeIoMapping(ServoPressStationSection.IoMappingMode.Positive, 3));
        Assert.Equal(0x13, ServoPressStationSection.EncodeIoMapping(ServoPressStationSection.IoMappingMode.Negative, 3));
        Assert.Equal(0x10, ServoPressStationSection.EncodeIoMapping(ServoPressStationSection.IoMappingMode.Always, 0));
        Assert.Equal(0x00, ServoPressStationSection.EncodeIoMapping(ServoPressStationSection.IoMappingMode.Disabled, 0));
    }
}
