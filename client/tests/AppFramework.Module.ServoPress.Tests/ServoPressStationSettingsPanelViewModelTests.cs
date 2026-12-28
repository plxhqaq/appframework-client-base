// ============================================================================
//  文件：ServoPressStationSettingsPanelViewModelTests.cs
//  说明：9 页签参数面板 VM 测试：全参数行覆盖、默认值、单位换算、位置补偿/物料检测、
//        触发模式联动、校验；确保无“假设置”（每项来自寄存器清单且有范围）。
// ============================================================================

using System.Text.Json;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressStationSettingsPanelViewModelTests
{
    [Fact]
    public void Load_BuildsAllCatalogRowsExceptSpecialTablesAndDerivedG0_02()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        int changes = 0;
        vm.Load(string.Empty, () => changes++);

        HashSet<string> rowCodes = [.. vm.MechanicalRows.Concat(vm.SensorRows).Concat(vm.LimitRows).Concat(vm.IoRows).Concat(vm.TriggerRows).Concat(vm.ClosedLoopRows).Select(r => r.Code)];
        Assert.DoesNotContain("G0-02", rowCodes); // 由软件触发模式联动
        Assert.Contains("G0-03", rowCodes);
        Assert.Contains("G0-05", rowCodes);
        Assert.Contains("P5-91", rowCodes);
        Assert.Equal(20, vm.CalibrationRows.Count);
        Assert.Equal(10, vm.CompensationRows.Count);

        // 每个设置描述符都必须出现在某行或作为特殊开关/表格处理
        foreach (ServoPressRegisterDescriptor d in ServoPressRegisterCatalog.All)
        {
            if (d.Code == "G0-02") continue;
            bool covered = rowCodes.Contains(d.Code)
                || d.Code == "PA-00" || d.Code == "G1-00"
                || d.Category == ServoPressSettingCategory.Calibration
                || d.Category == ServoPressSettingCategory.CompensationMaterial;
            Assert.True(covered, $"寄存器 {d.Code} 未在面板暴露");
        }

        // 默认值来自参数表
        ServoPressSettingRowViewModel p0_04 = vm.MechanicalRows.Single(r => r.Code == "P0-04");
        Assert.Equal("15", p0_04.ValueText);
        ServoPressSettingRowViewModel p5_88 = vm.IoRows.Single(r => r.Code == "P5-88");
        Assert.Equal("0x0A", p5_88.ValueText);
        ServoPressSettingRowViewModel p5_20 = vm.IoRows.Single(r => r.Code == "P5-20");
        Assert.Equal("0x01", p5_20.ValueText);

        Assert.Equal(50, 1000 / vm.SignalPollIntervalMs);
        Assert.Equal(100, vm.CurveSampleRateHz);
        Assert.Equal(500, vm.ResultSettleMs);
        Assert.Equal(5000, vm.ResultSettleTimeoutMs);
        Assert.Equal(100, vm.SignalDebounceMs);
        Assert.Equal(100, vm.TriggerDebounceMs);
        Assert.Equal(2000, vm.EnableDisableTimeoutMs);
        Assert.Equal(3, vm.OfflineFailureThreshold);
        Assert.Equal((int)ServoPressTriggerMode.Software, vm.TriggerModeIndex);

        // 断电重启参数提示必须可见（行描述 + 策略标记）
        ServoPressSettingRowViewModel p0_05 = vm.MechanicalRows.Single(r => r.Code == "P0-05");
        ServoPressSettingRowViewModel g0_72 = vm.ClosedLoopRows.Single(r => r.Code == "G0-72");
        Assert.True(p0_05.RequiresPowerCycle);
        Assert.True(g0_72.RequiresPowerCycle);
        Assert.Contains("断电重启", p0_05.Description, StringComparison.Ordinal);
        Assert.Contains("断电重启", g0_72.Description, StringComparison.Ordinal);
        Assert.False(vm.SensorRows.Single(r => r.Code == "G0-15").RequiresPowerCycle);
    }

    [Fact]
    public void TriggerModeIndex_MapsEnumAndSyncsG0Registers()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        Assert.Equal((int)ServoPressTriggerMode.Software, vm.TriggerModeIndex);
        vm.TriggerModeIndex = (int)ServoPressTriggerMode.Software;
        Assert.Equal(1, vm.Section.GetPressInt("G0-02"));
        Assert.Equal(0, vm.Section.GetPressInt("G0-03"));

        vm.TriggerModeIndex = (int)ServoPressTriggerMode.Hybrid;
        Assert.Equal(2, vm.Section.GetPressInt("G0-02"));
        vm.Section.SetPressValue("G0-03", 1);
        vm.TriggerModeIndex = (int)ServoPressTriggerMode.Io;
        Assert.Equal(0, vm.Section.GetPressInt("G0-02"));
        Assert.Equal(1, vm.Section.GetPressInt("G0-03"));

        vm.TriggerLogicIndex = (int)ServoPressSoftwareTriggerLogic.DualIo;
        Assert.True(vm.IsDualIo);
        Assert.Equal(9, vm.SecondTriggerFunctionalBit);
        Assert.Equal(ServoPressSecondTriggerSource.FunctionalInput, (ServoPressSecondTriggerSource)vm.SecondTriggerSourceIndex);
        vm.SecondTriggerSourceIndex = (int)ServoPressSecondTriggerSource.RawInput;
        Assert.False(vm.IsFunctionalSecond);
        vm.SecondTriggerRawInputIndex = 6;
        Assert.Empty(vm.Validate());
    }

    [Fact]
    public void MaterialInspection_EncodingViaViewModel()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        Assert.False(vm.MaterialInspectionEnabled);
        vm.MaterialInspectionEnabled = true;
        Assert.Equal(0x03, vm.Section.MaterialInspectionRaw);
        Assert.Contains("0x03", vm.MaterialInspectionHex);
        vm.MaterialInspectionReverse = true;
        Assert.Equal(0x13, vm.Section.MaterialInspectionRaw);
        vm.MaterialInspectionTerminal = 7;
        Assert.Equal(0x17, vm.Section.MaterialInspectionRaw);
        ServoPressSettingRowViewModel ioRow = vm.IoRows.Single(r => r.Code == "P5-91");
        Assert.Equal("0x17", ioRow.ValueText);
        vm.MaterialInspectionEnabled = false;
        Assert.Equal("0x00", ioRow.ValueText);
    }

    [Fact]
    public void CompensationAndCalibrationRows_RoundTrip()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Kilogram;
        vm.PositionCompensationEnabled = true;
        vm.CompensationRows[0].ThresholdText = "1500";
        vm.CompensationRows[0].PositionValueText = "0.25";
        vm.CompensationRows[9].ThresholdText = "3000";
        vm.CompensationRows[9].PositionValueText = "-0.40";
        Assert.Equal((1500, 25), vm.Section.GetCompensationPoint(1));
        Assert.Equal((3000, -40), vm.Section.GetCompensationPoint(10));

        vm.CalibrationEnabled = true;
        vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Newton;
        // 单位 N：输入 N 值会换算为整数 kg
        vm.CalibrationRows[0].SetPressureText = "9806.65"; // = 1000 kg
        vm.CalibrationRows[0].ActualPressureText = "9900";
        Assert.Equal(1000, vm.Section.GetCalibrationPoint(0).SetPressureKg);
        Assert.True(vm.CalibrationRows[0].IsValid);

        // 启用校正但只有 1 点（末点 < 额定 5000kg）→ 校验应报错
        IReadOnlyList<string> errors = vm.Validate();
        Assert.Contains(errors, e => e.Contains("校正", StringComparison.Ordinal));
    }

    [Fact]
    public void UnitChange_RefreshesPressureRowsAndRoundTripsJson()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        vm.PressureDecimals = 4;
        vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Kilogram;
        ServoPressSettingRowViewModel rated = vm.SensorRows.Single(r => r.Code == "G0-15");
        Assert.Equal("5000.0000", rated.ValueText);

        // 切换到自定义 kN：1 kg = 0.00980665 kN
        vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Custom;
        vm.CustomPressureUnitName = "kN";
        vm.CustomPressureUnitFactor = 0.00980665;
        Assert.True(vm.IsCustomUnit);
        Assert.Equal("kN", rated.UnitLabel);
        Assert.Equal("49.0333", rated.ValueText); // 5000*0.00980665 = 49.03325 -> F4 = 49.0333
        Assert.Contains("kN", vm.UnitPreviewText);

        // 修改压力行（按 kN 输入 98.0665 -> 10000 kg）
        rated.ValueText = "98.0665";
        Assert.Equal(10000, vm.Section.SensorRatedPressureKg);
        Assert.True(rated.IsValid);

        string json = vm.WriteTo();
        ServoPressStationSettingsPanelViewModel vm2 = new();
        vm2.Load(json, () => { });
        Assert.Equal(ServoPressureUnitMode.Custom, vm2.Section.PressureUnitMode);
        Assert.Equal("kN", vm2.Section.CustomPressureUnitName);
        Assert.Equal(0.00980665, vm2.Section.CustomPressureUnitFactor, 8);
        Assert.Equal(10000, vm2.Section.SensorRatedPressureKg);
        Assert.Equal(10, vm2.CompensationRows.Count);
        Assert.Equal(20, vm2.CalibrationRows.Count);
    }

    [Fact]
    public void InvalidRowText_ReportsParseErrorAndBlocksValidate()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        ServoPressSettingRowViewModel rated = vm.SensorRows.Single(r => r.Code == "G0-15");
        rated.ValueText = "not-a-number";
        Assert.False(rated.IsValid);
        Assert.NotNull(rated.ParseError);
        Assert.Contains(vm.Validate(), e => e.Contains("G0-15", StringComparison.Ordinal));

        // IO 行无效 HEX
        ServoPressSettingRowViewModel p5 = vm.IoRows.Single(r => r.Code == "P5-20");
        p5.ValueText = "ZZ";
        Assert.False(p5.IsValid);
    }

    [Fact]
    public void DefaultSettings_ValidateCleanly()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load("{}", () => { });
        Assert.Empty(vm.Validate());
    }

    [Fact]
    public async Task ReadAndWritePress_RoundTripsThroughPanel()
    {
        FakeServoPressTransport transport = new();
        FakeServoPressDevice device = new(transport);
        // 先用寄存器目录默认值填充模拟压机，再覆盖需要验证的点位
        foreach (ServoPressRegisterDescriptor descriptor in ServoPressRegisterCatalog.All)
        {
            ushort[] encoded = Runtime.ServoPressParameterWriter.EncodeDescriptor(descriptor, descriptor.DefaultValue);
            for (int i = 0; i < encoded.Length; i++)
            {
                transport.SetRegister(descriptor.Address + i, encoded[i]);
            }
        }

        // G0-02=1（软件触发）、G0-15=4321、P5-91=0x13、PA-00=1、PA-01=1200、PA-03=25
        transport.SetRegister(32770, 1);
        transport.SetRegister(32771, 0);
        transport.SetInt32(32783, 4321);
        transport.SetRegister(1371, 0x13);
        transport.SetRegister(2560, 1);
        transport.SetInt32(2561, 1200);
        transport.SetInt32(2563, 25);

        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        vm.BindDeviceResolver(() => device);
        Assert.Contains("在线", vm.PressStatusText);
        vm.ResponseTimeoutMs = 450;
        vm.RetryCount = 4;

        await vm.ReadFromPressAsync();
        Assert.Equal(450, transport.AppliedResponseTimeoutMs);
        Assert.Equal(4, transport.AppliedRetryCount);
        Assert.Equal(4321, vm.Section.SensorRatedPressureKg);
        Assert.Equal(0x13, vm.Section.MaterialInspectionRaw);
        Assert.True(vm.Section.PositionCompensationEnabled);
        Assert.Equal((1200, 25), vm.Section.GetCompensationPoint(1));
        Assert.Equal(ServoPressTriggerMode.Software, vm.Section.TriggerMode);
        ServoPressSettingRowViewModel rated = vm.SensorRows.Single(r => r.Code == "G0-15");
        Assert.Equal(ServoPressUnitModeText(vm), rated.UnitLabel);
        Assert.Contains("已从压机读取", vm.PressStatusText);

        // 修改后写回并回读校验
        vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Kilogram;
        vm.PressureDecimals = 0;
        rated = vm.SensorRows.Single(r => r.Code == "G0-15");
        rated.ValueText = "5000";
        vm.MaterialInspectionTerminal = 3;
        vm.MaterialInspectionReverse = false; // 0x03
        await vm.WriteToPressAsync();
        Assert.Equal(5000, transport.GetInt32(32783));
        Assert.Equal(0x03, transport.GetRegister(1371));
        Assert.Contains("回读一致", vm.PressStatusText);
    }

    [Fact]
    public async Task WriteToPress_ReportsPowerCycleParameterRequirement()
    {
        FakeServoPressTransport transport = new();
        FakeServoPressDevice device = new(transport);
        foreach (ServoPressRegisterDescriptor descriptor in ServoPressRegisterCatalog.All)
        {
            ushort[] encoded = Runtime.ServoPressParameterWriter.EncodeDescriptor(descriptor, descriptor.DefaultValue);
            for (int i = 0; i < encoded.Length; i++)
            {
                transport.SetRegister(descriptor.Address + i, encoded[i]);
            }
        }

        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        vm.BindDeviceResolver(() => device);
        vm.SignalDebounceMs = 0;
        ServoPressSettingRowViewModel g0_72 = vm.ClosedLoopRows.Single(r => r.Code == "G0-72");
        g0_72.ValueText = "1";
        await vm.WriteToPressAsync();

        Assert.Equal(1, transport.GetRegister(32840));
        Assert.Contains("回读一致", vm.PressStatusText);
        Assert.Contains("断电重启", vm.PressStatusText);
        Assert.Contains("G0-72 外部光栅尺计数方向", vm.PressStatusText);
    }

    private static string ServoPressUnitModeText(ServoPressStationSettingsPanelViewModel vm) => vm.Section.UnitConverter.UnitName;
}
