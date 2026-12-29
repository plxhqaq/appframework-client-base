// ============================================================================
//  文件：ServoPressStationSettingsPanelViewModelTests.cs
//  说明：6 页签参数面板 VM 测试：全参数行覆盖、默认值、单位换算、位置补偿/物料检测、
//        触发模式联动、校验；确保无“假设置”（每项来自寄存器清单且有范围）。
// ============================================================================

using System.Text.Json;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Service.Persistence;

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
    public void SoftwareSettingRows_BindAllSoftwareSettingsAndConditionalEnabledStates()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        int changes = 0;
        vm.Load(string.Empty, () => changes++);

        Assert.Equal(12, vm.ConnectionSettingRows.Count);
        Assert.Equal(5, vm.UnitSettingRows.Count);
        Assert.Equal(12, vm.TriggerSettingRows.Count);
        Assert.Equal(2, vm.AutoZeroSettingRows.Count);
        Assert.Single(vm.CompensationToggleRows);
        Assert.Equal(3, vm.MaterialInspectionRows.Count);
        Assert.Single(vm.CalibrationToggleRows);
        Assert.All(vm.ConnectionSettingRows, r =>
        {
            Assert.True(r.ShowNumber);
            Assert.False(r.ShowText);
            Assert.True(r.IsValid);
        });

        ServoPressSoftwareSettingRowViewModel poll = vm.ConnectionSettingRows.Single(r => r.DisplayName == "运行态信号轮询周期");
        Assert.Equal(20, poll.NumberValue);
        poll.NumberValue = 40;
        Assert.Equal(40, vm.SignalPollIntervalMs);
        ServoPressSoftwareSettingRowViewModel debounce = vm.ConnectionSettingRows.Single(r => r.DisplayName == "交互信号防抖");
        Assert.Equal(100, debounce.NumberValue);
        debounce.NumberValue = 150;
        Assert.Equal(150, vm.SignalDebounceMs);
        ServoPressSoftwareSettingRowViewModel timeout = vm.ConnectionSettingRows.Single(r => r.DisplayName == "断使能等待超时");
        timeout.NumberValue = 2500;
        Assert.Equal(2500, vm.EnableDisableTimeoutMs);

        // 单位：自定义名称/系数仅在“自定义”模式下可用
        ServoPressSoftwareSettingRowViewModel unitMode = vm.UnitSettingRows.Single(r => r.DisplayName == "显示单位");
        ServoPressSoftwareSettingRowViewModel customName = vm.UnitSettingRows.Single(r => r.DisplayName == "自定义单位名称");
        ServoPressSoftwareSettingRowViewModel customFactor = vm.UnitSettingRows.Single(r => r.DisplayName == "自定义单位换算系数");
        Assert.True(unitMode.ShowCombo);
        Assert.False(customName.IsEnabled);
        Assert.False(customFactor.IsEnabled);
        unitMode.SelectedOptionValue = (int)ServoPressureUnitMode.Custom;
        Assert.True(vm.IsCustomUnit);
        Assert.True(customName.IsEnabled);
        Assert.True(customFactor.IsEnabled);
        customName.ValueText = "kN";
        customFactor.NumberValue = 0.01;
        Assert.Equal("kN", vm.CustomPressureUnitName);
        Assert.Equal(0.01, vm.CustomPressureUnitFactor, 8);

        // 触发：双 IO 选项随触发逻辑联动；第二触发点来源联动功能位/物理端子
        ServoPressSoftwareSettingRowViewModel source = vm.TriggerSettingRows.Single(r => r.DisplayName == "双 IO 第二触发点来源");
        ServoPressSoftwareSettingRowViewModel bit = vm.TriggerSettingRows.Single(r => r.DisplayName == "第二触发点功能输入位");
        ServoPressSoftwareSettingRowViewModel terminal = vm.TriggerSettingRows.Single(r => r.DisplayName == "第二触发点物理端子");
        Assert.False(source.IsEnabled);
        Assert.False(bit.IsEnabled);
        Assert.False(terminal.IsEnabled);
        vm.TriggerLogicIndex = (int)ServoPressSoftwareTriggerLogic.DualIo;
        Assert.True(source.IsEnabled);
        Assert.True(bit.IsEnabled);
        Assert.False(terminal.IsEnabled);
        source.SelectedOptionValue = (long)ServoPressSecondTriggerSource.RawInput;
        Assert.False(bit.IsEnabled);
        Assert.True(terminal.IsEnabled);
        terminal.NumberValue = 6;
        Assert.Equal(6, vm.SecondTriggerRawInputIndex);

        // 序列号门控仅在软件触发模式可用
        ServoPressSoftwareSettingRowViewModel requireSn = vm.TriggerSettingRows.Single(r => r.DisplayName == "软件触发前校验序列号");
        Assert.True(requireSn.ShowSwitch);
        Assert.True(requireSn.IsEnabled);
        vm.TriggerModeIndex = (int)ServoPressTriggerMode.Hybrid;
        Assert.False(requireSn.IsEnabled);
        vm.TriggerModeIndex = (int)ServoPressTriggerMode.Software;
        Assert.True(requireSn.IsEnabled);

        // 自动零漂校正：延迟时间仅在开启后可用
        ServoPressSoftwareSettingRowViewModel autoEnabled = vm.AutoZeroSettingRows.Single(r => r.Code == "F3-09" && r.ShowSwitch);
        ServoPressSoftwareSettingRowViewModel autoDelay = vm.AutoZeroSettingRows.Single(r => r.Code == "F3-09" && r.ShowNumber);
        Assert.False(autoEnabled.BoolValue);
        Assert.False(autoDelay.IsEnabled);
        autoEnabled.BoolValue = true;
        Assert.True(vm.AutoZeroDriftEnabled);
        Assert.True(autoDelay.IsEnabled);
        autoDelay.NumberValue = 5000;
        Assert.Equal(5000, vm.AutoZeroDriftDelayMs);

        // 补偿/物料/校正开关
        ServoPressSoftwareSettingRowViewModel comp = vm.CompensationToggleRows.Single();
        comp.BoolValue = true;
        Assert.True(vm.PositionCompensationEnabled);
        ServoPressSoftwareSettingRowViewModel material = vm.MaterialInspectionRows.Single(r => r.DisplayName == "启用物料检测");
        material.BoolValue = true;
        Assert.True(vm.MaterialInspectionEnabled);
        Assert.Equal(0x03, vm.Section.MaterialInspectionRaw);
        vm.CalibrationToggleRows.Single().BoolValue = true;
        Assert.True(vm.CalibrationEnabled);
        Assert.True(changes > 0);
    }

    [Fact]
    public void CompensationAndCalibrationRows_NumericApiRoundTrip()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });
        vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Kilogram;
        vm.PositionCompensationEnabled = true;
        vm.CompensationRows[0].ThresholdValue = 1500;
        vm.CompensationRows[0].PositionValue = 0.25;
        vm.CompensationRows[9].ThresholdValue = 3000;
        vm.CompensationRows[9].PositionValue = -0.40;
        Assert.Equal(1500, vm.CompensationRows[0].ThresholdValue);
        Assert.Equal(0.25, vm.CompensationRows[0].PositionValue, 2);
        Assert.Equal((1500, 25), vm.Section.GetCompensationPoint(1));
        Assert.Equal((3000, -40), vm.Section.GetCompensationPoint(10));

        vm.CalibrationEnabled = true;
        vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Newton;
        vm.CalibrationRows[0].SetPressureValue = 9806.65; // ≈ 1000 kg
        vm.CalibrationRows[0].ActualPressureValue = 9900;
        Assert.Equal(1000, vm.Section.GetCalibrationPoint(0).SetPressureKg);
        Assert.Equal(1010, vm.Section.GetCalibrationPoint(0).ActualPressureKg);
        Assert.Equal(9806.65, vm.CalibrationRows[0].SetPressureValue, 3);
        Assert.True(vm.CalibrationRows[0].IsValid);
        Assert.Equal(2, ServoPressCompensationRowViewModel.PositionDecimalsValue);
    }

    [Fact]
    public void AutoZeroDriftSettings_DefaultClampAndJsonRoundTrip()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load("{}", () => { });
        Assert.False(vm.AutoZeroDriftEnabled);
        Assert.Equal(3000, vm.AutoZeroDriftDelayMs);

        vm.AutoZeroDriftEnabled = true;
        vm.AutoZeroDriftDelayMs = -100;
        Assert.Equal(0, vm.AutoZeroDriftDelayMs);
        vm.AutoZeroDriftDelayMs = 99999999;
        Assert.Equal(600000, vm.AutoZeroDriftDelayMs);
        vm.AutoZeroDriftDelayMs = 4500;

        string json = vm.WriteTo();
        ServoPressStationSettingsPanelViewModel vm2 = new();
        vm2.Load(json, () => { });
        Assert.True(vm2.AutoZeroDriftEnabled);
        Assert.Equal(4500, vm2.AutoZeroDriftDelayMs);
        Assert.True(vm2.AutoZeroSettingRows.Single(r => r.ShowSwitch).BoolValue);
        Assert.Equal(4500, vm2.AutoZeroSettingRows.Single(r => r.ShowNumber).NumberValue);
        Assert.True(vm2.AutoZeroSettingRows.Single(r => r.ShowNumber).IsEnabled);
    }

    [Fact]
    public void UnitEdits_DoNotPolluteGlobalContext_BeforeSave_AndPersistThroughWriteTo()
    {
        // 全局单位上下文的唯一事实源 = 运行时已保存段（ServoPressContext.LoadStationSection 灌入）；
        // 面板编辑未保存前不得改写它（否则步序列/档案步序/保存元数据与主页实时压力口径分裂，取消编辑还会留脏单位）。
        ServoPressStationSection saved = ServoPressStationSection.CreateDefault(); // 默认 Newton
        ServoPressUnitContext.Update(saved);
        try
        {
            ServoPressStationSettingsPanelViewModel vm = new();
            vm.Load(JsonSerializer.Serialize(saved), () => { });

            vm.PressureUnitModeIndex = (int)ServoPressureUnitMode.Custom;
            vm.CustomPressureUnitName = "kN";
            vm.CustomPressureUnitFactor = 0.00980665;

            // 未保存：全局上下文仍按已生效单位显示，面板自身预览已反映编辑值
            Assert.Equal("N", ServoPressUnitContext.Current.UnitName);
            Assert.Contains("kN", vm.UnitPreviewText);

            // 单位三字段随 WriteTo 往返持久（保存链路依赖此序列化结果）
            ServoPressStationSection reloaded = JsonSerializer.Deserialize<ServoPressStationSection>(vm.WriteTo())!;
            Assert.Equal(ServoPressureUnitMode.Custom, reloaded.PressureUnitMode);
            Assert.Equal("kN", reloaded.CustomPressureUnitName);
            Assert.Equal(0.00980665, reloaded.CustomPressureUnitFactor, 12);
        }
        finally
        {
            ServoPressUnitContext.Update(saved);
        }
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

    [Fact]
    public void DisplayDecimalRows_AlignRangeWithProfileSavedValueRounding()
    {
        ServoPressStationSettingsPanelViewModel vm = new();
        vm.Load(string.Empty, () => { });

        // 显示小数位与档案「浮点数精度」同量程（0..20）：保存精度能设多细，显示就能开到位。
        ServoPressSoftwareSettingRowViewModel pressureRow = vm.UnitSettingRows.Single(r => r.DisplayName == "压力显示小数位");
        ServoPressSoftwareSettingRowViewModel positionRow = vm.UnitSettingRows.Single(r => r.DisplayName == "位置显示小数位");
        Assert.Equal(SavedValueRounding.MinDecimalPlaces, pressureRow.NumberMinimum);
        Assert.Equal(SavedValueRounding.MaxDecimalPlaces, pressureRow.NumberMaximum);
        Assert.Equal(SavedValueRounding.MinDecimalPlaces, positionRow.NumberMinimum);
        Assert.Equal(SavedValueRounding.MaxDecimalPlaces, positionRow.NumberMaximum);

        vm.PressureDecimals = 20;
        vm.PositionDecimals = 20;
        Assert.Equal(20, vm.Section.PressureDecimals);
        Assert.Equal(20, vm.Section.PositionDecimals);
        vm.PressureDecimals = SavedValueRounding.MaxDecimalPlaces + 10;
        Assert.Equal(SavedValueRounding.MaxDecimalPlaces, vm.Section.PressureDecimals);

        // 单位转换器同量程：F20 不再被旧 0..6 上限截成 6 位。
        ServoPressUnitConverter kg = ServoPressUnitConverter.Create(ServoPressureUnitMode.Kilogram, string.Empty, 1, 20);
        Assert.Equal("1000." + new string('0', 20), kg.FormatFromKg(1000));
    }
    private static string ServoPressUnitModeText(ServoPressStationSettingsPanelViewModel vm) => vm.Section.UnitConverter.UnitName;
}
