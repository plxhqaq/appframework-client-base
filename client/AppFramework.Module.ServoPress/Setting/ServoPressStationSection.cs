// ============================================================================
//  文件：ServoPressStationSection.cs
//  说明：伺服压机设备级设置（序列化进 ServoPressInstanceConfig.ParametersJson）。
//        结构（SchemaVersion=2）：
//          · 软件/采集/单位/触发配置（强类型属性，全部有消费方）；
//          · PressValues：按寄存器清单功能码存“寄存器工程整数”（P0/P9/G0/P5/G1/PA），
//            缺省由 ServoPressRegisterCatalog 默认值补齐；读写压机/回读/校验全部按清单驱动；
//          · 帮助方法：位置补偿 10 组、校正 20 点、物料检测 P5-91 语义编解码、IO 映射编解码。
//        旧 v1 参数不自动写压机：Normalize 发现无 PressValues 时按默认重建（由面板提示重新读取）。
// ============================================================================

using System.Text.Json.Serialization;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Service.Persistence;

namespace AppFramework.Module.ServoPress.Setting;

public sealed class ServoPressStationSection
{
    /// <summary>当前配置结构版本（v1 为旧错误地址模型；v2 为参数表对账模型）。</summary>
    public int SchemaVersion { get; set; } = 2;

    public static ServoPressStationSection CreateDefault()
    {
        ServoPressStationSection section = new();
        section.Normalize();
        return section;
    }

    // ========================================================================
    // 1. 连接、采集与单位（软件侧）
    // ========================================================================

    /// <summary>运行态实时快照周期(ms)：默认 20ms = 50Hz。</summary>
    public int SignalPollIntervalMs { get; set; } = 20;

    /// <summary>运行态曲线目标采样率(Hz)：默认 100。</summary>
    public int CurveSampleRateHz { get; set; } = 100;

    /// <summary>待机/未武装监督轮询周期(ms)。</summary>
    public int IdlePollIntervalMs { get; set; } = 200;

    /// <summary>武装等待触发轮询周期(ms)（约 30Hz）。</summary>
    public int ArmedPollIntervalMs { get; set; } = 33;

    /// <summary>结果稳态读取窗口(ms)：默认 500。</summary>
    public int ResultSettleMs { get; set; } = 500;

    /// <summary>结果稳态读取超时(ms)：默认 5000。</summary>
    public int ResultSettleTimeoutMs { get; set; } = 5000;

    /// <summary>交互信号防抖(ms)：状态/NG/OK/完成/报警等通信交互信号连续稳定该时长才采信；默认 100。</summary>
    public int SignalDebounceMs { get; set; } = 100;

    /// <summary>单事务响应超时(ms)：默认 300。</summary>
    public int ResponseTimeoutMs { get; set; } = 300;

    /// <summary>幂等读重试次数。</summary>
    public int RetryCount { get; set; } = 2;

    /// <summary>写入设备参数前等待压机断开使能的超时(ms)：默认 2000。</summary>
    public int EnableDisableTimeoutMs { get; set; } = 2000;

    /// <summary>连续失败判定离线阈值。</summary>
    public int OfflineFailureThreshold { get; set; } = 3;

    /// <summary>曲线原始点上限。</summary>
    public int CurvePointLimit { get; set; } = 200000;

    /// <summary>压力显示单位：默认 N（内部基准 kg；可切 kg/自定义）。</summary>
    public ServoPressureUnitMode PressureUnitMode { get; set; } = ServoPressureUnitMode.Newton;

    /// <summary>自定义单位名称（模式=Custom 时非空）。</summary>
    public string CustomPressureUnitName { get; set; } = string.Empty;

    /// <summary>自定义单位换算系数：1 kg = Factor × 自定义单位（>0）。</summary>
    public double CustomPressureUnitFactor { get; set; } = 1.0;

    /// <summary>压力显示小数位（仅界面显示；取值范围与档案「浮点数精度」对齐 0..20）。</summary>
    public int PressureDecimals { get; set; } = 1;

    /// <summary>位置显示小数位（仅界面显示；取值范围与档案「浮点数精度」对齐 0..20）。</summary>
    public int PositionDecimals { get; set; } = 2;

    // ========================================================================
    // 2. 触发/软件触发配置
    // ========================================================================

    /// <summary>触发模式（默认软件触发；与 G0-02/G0-03 联动）。</summary>
    public ServoPressTriggerMode TriggerMode { get; set; } = ServoPressTriggerMode.Software;

    /// <summary>软件触发逻辑：普通 / 双 IO。</summary>
    public ServoPressSoftwareTriggerLogic TriggerLogic { get; set; } = ServoPressSoftwareTriggerLogic.Normal;

    /// <summary>双 IO 第二触发点来源：功能输入位（默认）/物理输入端子。</summary>
    public ServoPressSecondTriggerSource SecondTriggerSource { get; set; } = ServoPressSecondTriggerSource.FunctionalInput;

    /// <summary>功能输入位索引（U5-17 bit 0..13；默认 9 = 原点信号）。</summary>
    public int SecondTriggerFunctionalBit { get; set; } = 9;

    /// <summary>物理输入端子号（SI1..SI12；默认 1）。</summary>
    public int SecondTriggerRawInputIndex { get; set; } = 1;

    public int TriggerDebounceMs { get; set; } = 100;

    /// <summary>双 IO 同步窗口(ms)：两输入均在窗口内激活才有效。</summary>
    public int DualIoTimingWindowMs { get; set; } = 300;

    /// <summary>F3/F4 触发脉冲宽度(ms)。</summary>
    public int TriggerPulseMs { get; set; } = 50;

    /// <summary>触发写入后等待压机进入运行/状态的确认超时(ms)。</summary>
    public int TriggerConfirmTimeoutMs { get; set; } = 2000;

    /// <summary>武装等待启动信号超时(ms)；0=不限时（默认 60s，避免误武装长期占线）。</summary>
    public int TriggerArmTimeoutMs { get; set; } = 60000;

    /// <summary>软件触发模式是否要求先校验序列号/许可后测试。</summary>
    public bool RequireSerialNumberBeforeStart { get; set; } = true;

    /// <summary>测试完成后的自动动作（默认不自动回原，操作员在主页复位）。</summary>
    public ServoPressAfterCompletedAction AfterCompletedAction { get; set; } = ServoPressAfterCompletedAction.None;

    /// <summary>运行结束后是否延迟自动执行一次零漂校正（F3-09）。</summary>
    public bool AutoZeroDriftEnabled { get; set; }

    /// <summary>运行结束后自动零漂校正的延迟时间(ms)，默认 3000。</summary>
    public int AutoZeroDriftDelayMs { get; set; } = 3000;

    /// <summary>NG 蜂鸣器挂接的输出功能寄存器码（P5-97..108 之一）；空 = 未启用。</summary>
    public string NgBuzzerOutputCode { get; set; } = string.Empty;

    /// <summary>NG 蜂鸣器强制触发时长(ms)，默认 1000；到时后把寄存器写回原值。</summary>
    public int NgBuzzerDurationMs { get; set; } = 1000;

    /// <summary>蜂鸣器可选输出点：地址 1377..1388（P5-97..P5-108）的输出功能映射寄存器。</summary>
    public static IReadOnlyList<string> NgBuzzerOutputCodes { get; } =
        ServoPressRegisterCatalog.All
            .Where(d => d.Address is >= 1377 and <= 1388)
            .Select(d => d.Code)
            .ToList();

    // ========================================================================
    // 3. 压机参数（寄存器工程整数，按功能码 Key）
    // ========================================================================

    /// <summary>功能码 → 寄存器工程整数值（32 位字段为组合后的值；缺省取清单默认）。</summary>
    public Dictionary<string, long> PressValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>补齐全部清单默认值、清理未知键（旧 v1 或无 PressValues 时按参数表默认重建）。</summary>
    public void Normalize()
    {
        PressValues ??= new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (PressValues.Comparer != StringComparer.OrdinalIgnoreCase)
        {
            PressValues = new Dictionary<string, long>(PressValues, StringComparer.OrdinalIgnoreCase);
        }

        HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);
        foreach (ServoPressRegisterDescriptor d in ServoPressRegisterCatalog.All)
        {
            known.Add(d.Code);
            if (!PressValues.TryGetValue(d.Code, out long value))
            {
                PressValues[d.Code] = d.DefaultValue;
            }
            else
            {
                PressValues[d.Code] = Math.Clamp(value, d.MinValue, d.MaxValue);
            }
        }

        foreach (string key in PressValues.Keys.Where(k => !known.Contains(k)).ToList())
        {
            PressValues.Remove(key);
        }

        SignalPollIntervalMs = Math.Clamp(SignalPollIntervalMs, 10, 1000);
        CurveSampleRateHz = Math.Clamp(CurveSampleRateHz, 1, 250);
        IdlePollIntervalMs = Math.Clamp(IdlePollIntervalMs, 50, 2000);
        ArmedPollIntervalMs = Math.Clamp(ArmedPollIntervalMs, 10, 500);
        ResultSettleMs = Math.Clamp(ResultSettleMs, 0, 5000);
        ResultSettleTimeoutMs = Math.Clamp(ResultSettleTimeoutMs, 100, 30000);
        SignalDebounceMs = Math.Clamp(SignalDebounceMs, 0, 2000);
        ResponseTimeoutMs = Math.Clamp(ResponseTimeoutMs, 50, 2000);
        RetryCount = Math.Clamp(RetryCount, 0, 5);
        EnableDisableTimeoutMs = Math.Clamp(EnableDisableTimeoutMs, 200, 10000);
        OfflineFailureThreshold = Math.Clamp(OfflineFailureThreshold, 1, 20);
        CurvePointLimit = Math.Clamp(CurvePointLimit, 1000, 1000000);
        PressureDecimals = Math.Clamp(PressureDecimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);
        PositionDecimals = Math.Clamp(PositionDecimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);
        SecondTriggerFunctionalBit = Math.Clamp(SecondTriggerFunctionalBit, 0, 13);
        SecondTriggerRawInputIndex = Math.Clamp(SecondTriggerRawInputIndex, 1, 12);
        TriggerDebounceMs = Math.Clamp(TriggerDebounceMs, 0, 2000);
        DualIoTimingWindowMs = Math.Clamp(DualIoTimingWindowMs, 0, 5000);
        TriggerPulseMs = Math.Clamp(TriggerPulseMs, 10, 1000);
        TriggerConfirmTimeoutMs = Math.Clamp(TriggerConfirmTimeoutMs, 100, 10000);
        TriggerArmTimeoutMs = Math.Clamp(TriggerArmTimeoutMs, 0, 3600000);
        AutoZeroDriftDelayMs = Math.Clamp(AutoZeroDriftDelayMs, 0, 600000);
        if (NgBuzzerOutputCode.Length > 0 && !NgBuzzerOutputCodes.Contains(NgBuzzerOutputCode))
        {
            NgBuzzerOutputCode = string.Empty;
        }
        NgBuzzerDurationMs = Math.Clamp(NgBuzzerDurationMs, 100, 60000);
        if (PressureUnitMode == ServoPressureUnitMode.Custom)
        {
            if (string.IsNullOrWhiteSpace(CustomPressureUnitName))
            {
                CustomPressureUnitName = "自定义";
            }

            if (!(CustomPressureUnitFactor > 0) || !double.IsFinite(CustomPressureUnitFactor))
            {
                CustomPressureUnitFactor = 1.0;
            }
        }

        SyncTriggerModeRegisters();
    }

    /// <summary>把软件触发模式同步到 G0-02（1 通讯/2 混合/0 IO）；软件模式下强制 G0-03=0。</summary>
    public void SyncTriggerModeRegisters()
    {
        PressValues["G0-02"] = TriggerMode switch
        {
            ServoPressTriggerMode.Software => 1L,
            ServoPressTriggerMode.Hybrid => 2L,
            _ => 0L
        };
        if (TriggerMode == ServoPressTriggerMode.Software)
        {
            PressValues["G0-03"] = 0L;
        }
    }

    // ---- 通用访问 ----

    public long GetPressValue(string code)
    {
        if (PressValues.TryGetValue(code, out long value))
        {
            return value;
        }

        ServoPressRegisterDescriptor descriptor = ServoPressRegisterCatalog.Find(code)
            ?? throw new KeyNotFoundException($"未知压机参数功能码：{code}");
        return descriptor.DefaultValue;
    }

    public void SetPressValue(string code, long value)
    {
        ServoPressRegisterDescriptor descriptor = ServoPressRegisterCatalog.Find(code)
            ?? throw new KeyNotFoundException($"未知压机参数功能码：{code}");
        PressValues[code] = Math.Clamp(value, descriptor.MinValue, descriptor.MaxValue);
    }

    public int GetPressInt(string code) => checked((int)GetPressValue(code));

    public void SetPressInt(string code, int value) => SetPressValue(code, value);

    public ServoPressUnitConverter UnitConverter =>
        ServoPressUnitConverter.Create(PressureUnitMode, CustomPressureUnitName, CustomPressureUnitFactor, PressureDecimals);

    // ---- 常用压机参数只读属性（算法/UI 便捷访问；写用 SetPressValue） ----

    [JsonIgnore] public int SensorRatedPressureKg => GetPressInt("G0-15");
    [JsonIgnore] public int GlobalPressureLimitKg => GetPressInt("G0-38");
    [JsonIgnore] public int TorqueLimitPercent => GetPressInt("G0-40");
    [JsonIgnore] public int RotationDirection => GetPressInt("P0-05");
    [JsonIgnore] public int EnableMode => GetPressInt("P0-03");
    [JsonIgnore] public int ExternalRasterResolutionPulsesPerMm => GetPressInt("G0-71");

    // ---- 物料检测（P5-91 语义封装） ----

    /// <summary>P5-91 原始编码。</summary>
    [JsonIgnore] public int MaterialInspectionRaw => GetPressInt("P5-91");

    [JsonIgnore]
    public bool MaterialInspectionEnabled
    {
        get => MaterialInspectionRaw != 0;
        set => UpdateMaterialInspection(value, MaterialInspectionReverse, MaterialInspectionTerminal);
    }

    [JsonIgnore]
    public bool MaterialInspectionReverse
    {
        get
        {
            int raw = MaterialInspectionRaw;
            return raw >= 0x11 && raw <= 0x1C;
        }
        set => UpdateMaterialInspection(MaterialInspectionEnabled, value, MaterialInspectionTerminal);
    }

    /// <summary>物料检测输入端子 1..12（默认 Si3）。</summary>
    [JsonIgnore]
    public int MaterialInspectionTerminal
    {
        get
        {
            int raw = MaterialInspectionRaw;
            int terminal = raw & 0x0F;
            return terminal is >= 1 and <= 12 ? terminal : 3;
        }
        set => UpdateMaterialInspection(MaterialInspectionEnabled, MaterialInspectionReverse, value);
    }

    public void UpdateMaterialInspection(bool enabled, bool reverse, int terminal)
    {
        terminal = Math.Clamp(terminal, 1, 12);
        int raw = enabled ? (reverse ? (0x10 | terminal) : terminal) : 0;
        SetPressValue("P5-91", raw);
    }

    // ---- 位置补偿（PA 区，10 组） ----

    /// <summary>读取第 i 组（oneBasedIndex=1..10）：压力阈值 kg（int32）、补偿值寄存器 0.01mm（int32）。</summary>
    public (int PressureThresholdKg, int PositionHundredthMm) GetCompensationPoint(int oneBasedIndex)
    {
        int i = Math.Clamp(oneBasedIndex, 1, ServoPressPlcAddresses.CompensationPointCount);
        string thresholdCode = $"PA-{4 * i - 3:00}";
        string valueCode = $"PA-{4 * i - 1:00}";
        return (GetPressInt(thresholdCode), GetPressInt(valueCode));
    }

    public void SetCompensationPoint(int oneBasedIndex, int pressureThresholdKg, int positionHundredthMm)
    {
        int i = Math.Clamp(oneBasedIndex, 1, ServoPressPlcAddresses.CompensationPointCount);
        SetPressValue($"PA-{4 * i - 3:00}", pressureThresholdKg);
        SetPressValue($"PA-{4 * i - 1:00}", positionHundredthMm);
    }

    [JsonIgnore]
    public bool PositionCompensationEnabled
    {
        get => GetPressInt("PA-00") != 0;
        set => SetPressValue("PA-00", value ? 1 : 0);
    }

    // ---- 压力校正（G1 区，20 组） ----

    public (int SetPressureKg, int ActualPressureKg) GetCalibrationPoint(int zeroBasedIndex)
    {
        int i = Math.Clamp(zeroBasedIndex, 0, ServoPressPlcAddresses.CalibrationPointCount - 1);
        string setCode = $"G1-{1 + i * 4:00}";
        string actualCode = $"G1-{3 + i * 4:00}";
        return (GetPressInt(setCode), GetPressInt(actualCode));
    }

    public void SetCalibrationPoint(int zeroBasedIndex, int setPressureKg, int actualPressureKg)
    {
        int i = Math.Clamp(zeroBasedIndex, 0, ServoPressPlcAddresses.CalibrationPointCount - 1);
        SetPressValue($"G1-{1 + i * 4:00}", setPressureKg);
        SetPressValue($"G1-{3 + i * 4:00}", actualPressureKg);
    }

    [JsonIgnore]
    public bool CalibrationEnabled
    {
        get => GetPressInt("G1-00") != 0;
        set => SetPressValue("G1-00", value ? 1 : 0);
    }

    /// <summary>兼容旧调用名：补齐全部参数默认值。</summary>
    public void NormalizeCalibrationPoints() => Normalize();

    public void NormalizeCompensationPoints() => Normalize();

    // ========================================================================
    // 4. 校验
    // ========================================================================

    /// <summary>校验全部设置；返回错误列表（空=可写压机/保存）。</summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];

        foreach (ServoPressRegisterDescriptor d in ServoPressRegisterCatalog.All)
        {
            long value = GetPressValue(d.Code);
            if (value < d.MinValue || value > d.MaxValue)
            {
                errors.Add($"{d.Code} {d.DisplayName} = {value}，超出范围 {d.MinValue}..{d.MaxValue}");
            }
        }

        if (SensorNoLoadVoltage == SensorRatedVoltage)
        {
            errors.Add("传感器空载电压与额定电压不能相同（G0-13/G0-14）");
        }

        long upper = GetPressValue("G0-51");
        long lower = GetPressValue("G0-53");
        if (upper != 0 && lower != 0 && upper >= lower)
        {
            errors.Add("软件上限位必须小于软件下限位（G0-51/G0-53）");
        }

        if (CalibrationEnabled)
        {
            long lastSet = int.MinValue;
            for (int i = 0; i < ServoPressPlcAddresses.CalibrationPointCount; i++)
            {
                (int set, _) = GetCalibrationPoint(i);
                if (i == 0 && set <= 0)
                {
                    errors.Add("启用校正时第 1 点设定压力必须 > 0");
                    break;
                }

                if (set < lastSet)
                {
                    errors.Add($"校正点 {i + 1} 设定压力必须按从小到大排列");
                    break;
                }

                lastSet = set;
            }

            if (CalibrationEnabled && lastSet < SensorRatedPressureKg)
            {
                errors.Add("启用校正时最后一个校正点设定压力必须 ≥ 传感器额定压力");
            }
        }

        if (PressureUnitMode == ServoPressureUnitMode.Custom)
        {
            if (string.IsNullOrWhiteSpace(CustomPressureUnitName))
            {
                errors.Add("自定义单位名称不能为空");
            }

            if (!(CustomPressureUnitFactor > 0) || !double.IsFinite(CustomPressureUnitFactor))
            {
                errors.Add("自定义单位换算系数必须 > 0");
            }
        }

        if (TriggerLogic == ServoPressSoftwareTriggerLogic.DualIo)
        {
            if (SecondTriggerSource == ServoPressSecondTriggerSource.FunctionalInput
                && (SecondTriggerFunctionalBit < 0 || SecondTriggerFunctionalBit > 13))
            {
                errors.Add("双 IO 第二触发功能位必须在 0..13");
            }

            if (SecondTriggerSource == ServoPressSecondTriggerSource.RawInput
                && (SecondTriggerRawInputIndex < 1 || SecondTriggerRawInputIndex > 12))
            {
                errors.Add("双 IO 第二触发物理端子必须在 SI1..SI12");
            }
        }

        return errors;
    }

    public int SensorNoLoadVoltage => GetPressInt("G0-13");
    public int SensorRatedVoltage => GetPressInt("G0-14");

    // ---- IO 映射编解码（P5 输入/输出映射） ----

    public enum IoMappingMode
    {
        Disabled = 0,
        Positive = 1,
        Negative = 2,
        Always = 3
    }

    /// <summary>解码 IO 映射原始值：0x00 禁用；0x10 始终有效；低位 1..N 正逻辑；0x10|低位 负逻辑。</summary>
    public static (IoMappingMode Mode, int Terminal) DecodeIoMapping(int raw)
    {
        if (raw == 0x00) return (IoMappingMode.Disabled, 0);
        if (raw == 0x10) return (IoMappingMode.Always, 0);
        int terminal = raw & 0x0F;
        bool negative = (raw & 0x10) != 0;
        if (terminal != 0)
        {
            return (negative ? IoMappingMode.Negative : IoMappingMode.Positive, terminal);
        }

        // 未知编码：保留原值按禁用展示（调用方另存 raw）
        return (IoMappingMode.Disabled, 0);
    }

    /// <summary>按模式/端子号编码 IO 映射原始值（输入端子 1..12，输出 1..8）。</summary>
    public static int EncodeIoMapping(IoMappingMode mode, int terminal, int maxTerminal = 12)
    {
        terminal = Math.Clamp(terminal, 1, Math.Max(1, maxTerminal));
        return mode switch
        {
            IoMappingMode.Disabled => 0x00,
            IoMappingMode.Always => 0x10,
            IoMappingMode.Positive => terminal,
            IoMappingMode.Negative => 0x10 | terminal,
            _ => 0x00
        };
    }
}
