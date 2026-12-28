// ============================================================================
//  文件：ServoPressStationSettingsPanelViewModel.cs
//  说明：伺服压机硬件实例参数面板 ViewModel（9 页签，参数表 + 审计补入项全覆盖）。
//        实现 IHardwareParametersPanel，把 ServoPressInstanceConfig.ParametersJson 反序列化为
//        ServoPressStationSection；所有寄存器设置项由 ServoPressRegisterCatalog 生成行 VM，
//        保证「每个 UI 字段都有功能码/地址/默认值/范围」且不再出现假设置：
//          1 连接/采集与单位；2 机械与回原；3 传感器与压力；4 限位与安全；
//          5 IO 映射；6 补偿与物料检测（PA 位置补偿 10 组 + P5-91 物料检测）；
//          7 触发与软件触发；8 位置全闭环；9 压力校正（G1 20 点）。
//        步序（H 区）不在此面板：步序属于档案段，随档案在档案设置页编辑。
// ============================================================================

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Setting;

/// <summary>单个寄存器参数行（按显示单位格式化/解析，压力类随显示单位动态换算）。</summary>
public sealed class ServoPressSettingRowViewModel : INotifyPropertyChanged
{
    private readonly ServoPressStationSection _section;
    private readonly Action _onChanged;
    private readonly bool _hexDisplay;
    private string _text;
    private string? _parseError;

    public ServoPressSettingRowViewModel(
        ServoPressRegisterDescriptor descriptor,
        ServoPressStationSection section,
        Action onChanged,
        bool hexDisplay = false)
    {
        Descriptor = descriptor;
        _section = section;
        _onChanged = onChanged;
        _hexDisplay = hexDisplay;
        _text = Format();
    }

    public ServoPressRegisterDescriptor Descriptor { get; }
    public string Code => Descriptor.Code;
    public string DisplayName => Descriptor.DisplayName;
    public bool RequiresPowerCycle => ServoPressRegisterCatalog.RequiresPowerCycle(Descriptor);
    public string Description =>
        (string.IsNullOrWhiteSpace(Descriptor.Description) ? Descriptor.Unit : Descriptor.Description)
        + (RequiresPowerCycle ? "【修改后需断电重启生效】" : string.Empty);
    public string UnitLabel => Descriptor.IsPressure ? _section.UnitConverter.UnitName : Descriptor.Unit switch { "0.01mm" => "mm", "0.1mm/s" => "mm/s", _ => Descriptor.Unit };
    public string AddressLabel => $"{(Descriptor.Address):X4}/{Descriptor.Address}";
    public string RangeLabel => $"{Descriptor.MinValue}..{Descriptor.MaxValue}";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? ParseError
    {
        get => _parseError;
        private set
        {
            if (_parseError == value) return;
            _parseError = value;
            OnPropertyChanged();
        }
    }

    public string ValueText
    {
        get => _text;
        set
        {
            string text = value ?? string.Empty;
            if (_text == text) return;
            if (TryParse(text, out long raw, out string? error))
            {
                _section.SetPressValue(Descriptor.Code, raw);
                ParseError = null;
                _text = Format();
                OnPropertyChanged();
                _onChanged();
            }
            else
            {
                _text = text;
                ParseError = error;
                OnPropertyChanged();
            }
        }
    }

    public bool IsValid => ParseError is null;

    public void Refresh()
    {
        _text = ParseError is null ? Format() : _text;
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(UnitLabel));
    }

    private string Format()
    {
        ServoPressRegisterDescriptor d = Descriptor;
        long raw = _section.GetPressValue(d.Code);
        if (_hexDisplay)
        {
            return $"0x{raw:X2}";
        }

        if (d.IsPressure)
        {
            return _section.UnitConverter.FormatFromKg(raw);
        }

        if (d.Scale != 1.0)
        {
            double value = raw * d.Scale;
            int decimals = d.Scale >= 0.1 ? 1 : 2;
            return value.ToString("F" + decimals);
        }

        return raw.ToString();
    }

    private bool TryParse(string text, out long raw, out string? error)
    {
        raw = 0;
        error = null;
        text = text.Trim();
        if (text.Length == 0)
        {
            error = $"{DisplayName} 不能为空";
            return false;
        }

        ServoPressRegisterDescriptor d = Descriptor;
        double value;
        if (_hexDisplay)
        {
            string s = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
            if (!long.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out long hex))
            {
                error = $"{DisplayName} 需要十六进制值（00..FF）";
                return false;
            }
            raw = hex;
        }
        else if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            error = $"{DisplayName} 需要数值";
            return false;
        }
        else if (d.IsPressure)
        {
            raw = (long)Math.Round(_section.UnitConverter.ToKg(value), MidpointRounding.AwayFromZero);
        }
        else
        {
            raw = (long)Math.Round(value / d.Scale, MidpointRounding.AwayFromZero);
        }

        if (raw < d.MinValue || raw > d.MaxValue)
        {
            error = $"{DisplayName} 超出范围 {d.MinValue}..{d.MaxValue}（{d.Unit}）";
            return false;
        }

        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>压力校正点行（20 点：设定压力/实测压力，内部 kg，界面显示单位）。</summary>
public sealed class ServoPressCalibrationRowViewModel : INotifyPropertyChanged
{
    private readonly ServoPressStationSection _section;
    private readonly Action _onChanged;
    private string _setText;
    private string _actualText;
    private string? _error;

    public ServoPressCalibrationRowViewModel(int index, ServoPressStationSection section, Action onChanged)
    {
        Index = index;
        _section = section;
        _onChanged = onChanged;
        (int set, int actual) = section.GetCalibrationPoint(index - 1);
        _setText = section.UnitConverter.FormatFromKg(set);
        _actualText = section.UnitConverter.FormatFromKg(actual);
    }

    public int Index { get; }
    public int DisplayIndex => Index;
    public string UnitLabel => _section.UnitConverter.UnitName;
    public string? Error { get => _error; private set { if (_error != value) { _error = value; OnPropertyChanged(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;

    public string SetPressureText
    {
        get => _setText;
        set
        {
            if (_setText == value) return;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double display) && double.IsFinite(display))
            {
                int kg = ServoPressUnitConverter.ToPressIntegerKg(_section.UnitConverter.ToKg(display));
                _section.SetCalibrationPoint(Index - 1, kg, _section.GetCalibrationPoint(Index - 1).ActualPressureKg);
                _setText = value ?? string.Empty;
                Error = null;
                OnPropertyChanged();
                _onChanged();
            }
            else
            {
                _setText = value ?? string.Empty;
                Error = "需要数值";
                OnPropertyChanged();
            }
        }
    }

    public string ActualPressureText
    {
        get => _actualText;
        set
        {
            if (_actualText == value) return;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double display) && double.IsFinite(display))
            {
                int kg = ServoPressUnitConverter.ToPressIntegerKg(_section.UnitConverter.ToKg(display));
                (int set, _) = _section.GetCalibrationPoint(Index - 1);
                _section.SetCalibrationPoint(Index - 1, set, kg);
                _actualText = value ?? string.Empty;
                Error = null;
                OnPropertyChanged();
                _onChanged();
            }
            else
            {
                _actualText = value ?? string.Empty;
                Error = "需要数值";
                OnPropertyChanged();
            }
        }
    }

    public bool IsValid => Error is null;

    public void Refresh()
    {
        (int set, int actual) = _section.GetCalibrationPoint(Index - 1);
        _setText = _section.UnitConverter.FormatFromKg(set);
        _actualText = _section.UnitConverter.FormatFromKg(actual);
        OnPropertyChanged(nameof(SetPressureText));
        OnPropertyChanged(nameof(ActualPressureText));
        OnPropertyChanged(nameof(UnitLabel));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>位置补偿行（10 组：压力阈值显示单位 + 位置补偿值 mm）。</summary>
public sealed class ServoPressCompensationRowViewModel : INotifyPropertyChanged
{
    private readonly ServoPressStationSection _section;
    private readonly Action _onChanged;
    private string _thresholdText;
    private string _positionText;
    private string? _error;

    public ServoPressCompensationRowViewModel(int index, ServoPressStationSection section, Action onChanged)
    {
        Index = index;
        _section = section;
        _onChanged = onChanged;
        (int threshold, int pos) = section.GetCompensationPoint(index);
        _thresholdText = section.UnitConverter.FormatFromKg(threshold);
        _positionText = (pos / 100.0).ToString("F2");
    }

    public int Index { get; }
    public string ThresholdUnitLabel => _section.UnitConverter.UnitName;
    public string? Error { get => _error; private set { if (_error != value) { _error = value; OnPropertyChanged(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;

    public string ThresholdText
    {
        get => _thresholdText;
        set
        {
            if (_thresholdText == value) return;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double display) && double.IsFinite(display))
            {
                int kg = ServoPressUnitConverter.ToPressIntegerKg(_section.UnitConverter.ToKg(display));
                (_, int pos) = _section.GetCompensationPoint(Index);
                _section.SetCompensationPoint(Index, kg, pos);
                _thresholdText = value ?? string.Empty;
                Error = null;
                OnPropertyChanged();
                _onChanged();
            }
            else
            {
                _thresholdText = value ?? string.Empty;
                Error = "需要数值";
                OnPropertyChanged();
            }
        }
    }

    public string PositionValueText
    {
        get => _positionText;
        set
        {
            if (_positionText == value) return;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mm) && double.IsFinite(mm))
            {
                int hundredth = (int)Math.Round(mm * 100.0, MidpointRounding.AwayFromZero);
                (int threshold, _) = _section.GetCompensationPoint(Index);
                _section.SetCompensationPoint(Index, threshold, hundredth);
                _positionText = value ?? string.Empty;
                Error = null;
                OnPropertyChanged();
                _onChanged();
            }
            else
            {
                _positionText = value ?? string.Empty;
                Error = "需要数值";
                OnPropertyChanged();
            }
        }
    }

    public bool IsValid => Error is null;

    public void Refresh()
    {
        (int threshold, int pos) = _section.GetCompensationPoint(Index);
        _thresholdText = _section.UnitConverter.FormatFromKg(threshold);
        _positionText = (pos / 100.0).ToString("F2");
        OnPropertyChanged(nameof(ThresholdText));
        OnPropertyChanged(nameof(PositionValueText));
        OnPropertyChanged(nameof(ThresholdUnitLabel));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>伺服压机硬件实例参数面板 ViewModel（9 页签）。</summary>
public sealed class ServoPressStationSettingsPanelViewModel : INotifyPropertyChanged, IHardwareParametersPanel, IHardwareDeviceAwarePanel
{
    private Action? _changed;
    private Func<IHardwareDevice?>? _deviceResolver;
    private readonly ServoPressParameterWriter _pressWriter = new();
    private string _pressStatusText = "读取/写入压机需压机在线；写入前校验并回读。";
    private bool _pressBusy;
    private ServoPressStationSection _section = ServoPressStationSection.CreateDefault();

    public event PropertyChangedEventHandler? PropertyChanged;

    public ServoPressStationSection Section
    {
        get => _section;
        private set
        {
            _section = value;
            OnPropertyChanged();
        }
    }

    // ===== 选项列表（索引=枚举值/寄存器值） =====
    public IReadOnlyList<string> PressureUnitModeOptions { get; } = ["kg", "N", "自定义"];
    public IReadOnlyList<string> InterfaceOptions { get; } = ["RS485", "RS232"];
    public IReadOnlyList<string> TriggerModeOptions { get; } = ["软件触发（默认）", "混合触发", "IO 触发"];
    public IReadOnlyList<string> TriggerLogicOptions { get; } = ["普通触发（启动运行）", "双 IO 触发（启动运行 + 第二触发点）"];
    public IReadOnlyList<string> SecondTriggerSourceOptions { get; } = ["功能输入位 U5-17", "物理输入端子 U5-15"];
    public IReadOnlyList<string> AfterCompletedOptions { get; } = ["不自动动作（操作员复位）", "自动复位回原"];
    public IReadOnlyList<string> FunctionalInputBitOptions { get; } =
    [
        "0 伺服使能", "1 启动运行", "2 暂停", "3 急停", "4 复位回原", "5 手自动切换", "6 正向点动",
        "7 反向点动", "8 安全光幕", "9 原点信号（默认）", "10 上限位", "11 下限位", "12 报警清除", "13 物料检测"
    ];

    // ===== 9 页签寄存器行集合 =====
    public ObservableCollection<ServoPressSettingRowViewModel> MechanicalRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> SensorRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> LimitRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> IoRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> TriggerRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> ClosedLoopRows { get; } = [];
    public ObservableCollection<ServoPressCalibrationRowViewModel> CalibrationRows { get; } = [];
    public ObservableCollection<ServoPressCompensationRowViewModel> CompensationRows { get; } = [];

    private readonly List<ServoPressSettingRowViewModel> _allRows = [];
    private readonly List<ServoPressCalibrationRowViewModel> _calibration = [];
    private readonly List<ServoPressCompensationRowViewModel> _compensation = [];

    // ===== 1 连接/采集与单位（软件侧） =====
    public int PrimaryInterfaceIndex { get => (int)Section.PrimaryInterface; set { Section.PrimaryInterface = (ServoPressInterfaceType)Math.Clamp(value, 0, 1); Dirty(); } }
    public bool SecondaryPortEnabled { get => Section.SecondaryPortEnabled; set { Section.SecondaryPortEnabled = value; Dirty(); } }
    public int SecondaryInterfaceIndex { get => (int)Section.SecondaryInterface; set { Section.SecondaryInterface = (ServoPressInterfaceType)Math.Clamp(value, 0, 1); Dirty(); } }
    public string SecondaryPortName { get => Section.SecondaryPortName; set { Section.SecondaryPortName = value ?? string.Empty; Dirty(); } }
    public int SignalPollIntervalMs { get => Section.SignalPollIntervalMs; set { Section.SignalPollIntervalMs = Math.Clamp(value, 10, 1000); Dirty(); } }
    public int CurveSampleRateHz { get => Section.CurveSampleRateHz; set { Section.CurveSampleRateHz = Math.Clamp(value, 1, 250); Dirty(); } }
    public int IdlePollIntervalMs { get => Section.IdlePollIntervalMs; set { Section.IdlePollIntervalMs = Math.Clamp(value, 50, 2000); Dirty(); } }
    public int ArmedPollIntervalMs { get => Section.ArmedPollIntervalMs; set { Section.ArmedPollIntervalMs = Math.Clamp(value, 10, 500); Dirty(); } }
    public int ResultSettleMs { get => Section.ResultSettleMs; set { Section.ResultSettleMs = Math.Clamp(value, 0, 5000); Dirty(); } }
    public int ResultSettleTimeoutMs { get => Section.ResultSettleTimeoutMs; set { Section.ResultSettleTimeoutMs = Math.Clamp(value, 100, 30000); Dirty(); } }
    public int SignalDebounceMs { get => Section.SignalDebounceMs; set { Section.SignalDebounceMs = Math.Clamp(value, 0, 2000); Dirty(); } }
    public int ResponseTimeoutMs { get => Section.ResponseTimeoutMs; set { Section.ResponseTimeoutMs = Math.Clamp(value, 50, 2000); Dirty(); } }
    public int RetryCount { get => Section.RetryCount; set { Section.RetryCount = Math.Clamp(value, 0, 5); Dirty(); } }
    public int EnableDisableTimeoutMs { get => Section.EnableDisableTimeoutMs; set { Section.EnableDisableTimeoutMs = Math.Clamp(value, 200, 10000); Dirty(); } }
    public int OfflineFailureThreshold { get => Section.OfflineFailureThreshold; set { Section.OfflineFailureThreshold = Math.Clamp(value, 1, 20); Dirty(); } }
    public int CurvePointLimit { get => Section.CurvePointLimit; set { Section.CurvePointLimit = Math.Clamp(value, 1000, 1000000); Dirty(); } }
    public int PressureDecimals { get => Section.PressureDecimals; set { Section.PressureDecimals = Math.Clamp(value, 0, 6); Dirty(); RefreshUnits(); } }
    public int PositionDecimals { get => Section.PositionDecimals; set { Section.PositionDecimals = Math.Clamp(value, 0, 6); Dirty(); } }

    public int PressureUnitModeIndex
    {
        get => (int)Section.PressureUnitMode;
        set
        {
            Section.PressureUnitMode = (ServoPressureUnitMode)Math.Clamp(value, 0, 2);
            OnPropertyChanged(nameof(IsCustomUnit));
            Dirty();
            RefreshUnits();
        }
    }

    public bool IsCustomUnit => Section.PressureUnitMode == ServoPressureUnitMode.Custom;
    public string CustomPressureUnitName { get => Section.CustomPressureUnitName; set { Section.CustomPressureUnitName = value ?? string.Empty; Dirty(); RefreshUnits(); } }
    public double CustomPressureUnitFactor { get => Section.CustomPressureUnitFactor; set { Section.CustomPressureUnitFactor = value > 0 ? value : 1.0; Dirty(); RefreshUnits(); } }
    public string UnitPreviewText
    {
        get
        {
            ServoPressUnitConverter c = Section.UnitConverter;
            return $"1 kg = {c.FactorFromKg:F6} {c.UnitName}；1000 kg = {c.FromKg(1000):F3} {c.UnitName}";
        }
    }

    // ===== 7 触发与软件触发 =====
    /// <summary>切换离开软件触发模式前的确认回调（由 View 注入弹窗；返回 false 则保持原模式）。</summary>
    public Func<ServoPressTriggerMode, bool>? ConfirmTriggerModeChange { get; set; }

    public int TriggerModeIndex
    {
        get => (int)Section.TriggerMode;
        set
        {
            ServoPressTriggerMode next = (ServoPressTriggerMode)Math.Clamp(value, 0, 2);
            if (next == Section.TriggerMode)
            {
                OnPropertyChanged();
                return;
            }

            if (next != ServoPressTriggerMode.Software && Section.TriggerMode == ServoPressTriggerMode.Software
                && ConfirmTriggerModeChange is { } confirm && !confirm(next))
            {
                OnPropertyChanged(); // 回读原索引
                return;
            }

            Section.TriggerMode = next;
            Section.SyncTriggerModeRegisters();
            Dirty();
            RefreshTriggerRows();
            OnPropertyChanged(nameof(IsSoftwareTriggerMode));
            OnPropertyChanged(nameof(TriggerModeWarningText));
            OnPropertyChanged(nameof(IsDualIo));
        }
    }

    public bool IsSoftwareTriggerMode => Section.TriggerMode == ServoPressTriggerMode.Software;

    /// <summary>非软件触发模式不支持项常显提示（空串=软件触发模式）。</summary>
    public string TriggerModeWarningText => Section.TriggerMode == ServoPressTriggerMode.Software
        ? string.Empty
        : Section.TriggerMode == ServoPressTriggerMode.Hybrid
            ? "当前为混合触发：物理 IO 也可直接启动，以下功能不可保证/不支持——序列号先校验后测试、MES 开工许可门控、软件双 IO 逻辑、软件按步序触发推进、软件暂停/跳步联锁。"
            : "当前为 IO 触发：物理 IO 直接启动压机，以下功能不支持——序列号先校验后测试、MES 开工许可门控、软件双 IO 逻辑、软件按步序触发推进、软件 F 参数运行触发/暂停/跳步（急停仍有效）。";

    public int TriggerLogicIndex { get => (int)Section.TriggerLogic; set { Section.TriggerLogic = (ServoPressSoftwareTriggerLogic)Math.Clamp(value, 0, 1); OnPropertyChanged(nameof(IsDualIo)); Dirty(); } }
    public bool IsDualIo => Section.TriggerLogic == ServoPressSoftwareTriggerLogic.DualIo;
    public int SecondTriggerSourceIndex { get => (int)Section.SecondTriggerSource; set { Section.SecondTriggerSource = (ServoPressSecondTriggerSource)Math.Clamp(value, 0, 1); OnPropertyChanged(nameof(IsFunctionalSecond)); Dirty(); } }
    public bool IsFunctionalSecond => Section.SecondTriggerSource == ServoPressSecondTriggerSource.FunctionalInput;
    public int SecondTriggerFunctionalBit { get => Section.SecondTriggerFunctionalBit; set { Section.SecondTriggerFunctionalBit = Math.Clamp(value, 0, 13); Dirty(); } }
    public int SecondTriggerRawInputIndex { get => Section.SecondTriggerRawInputIndex; set { Section.SecondTriggerRawInputIndex = Math.Clamp(value, 1, 12); Dirty(); } }
    public int TriggerDebounceMs { get => Section.TriggerDebounceMs; set { Section.TriggerDebounceMs = Math.Clamp(value, 0, 2000); Dirty(); } }
    public int DualIoTimingWindowMs { get => Section.DualIoTimingWindowMs; set { Section.DualIoTimingWindowMs = Math.Clamp(value, 0, 5000); Dirty(); } }
    public int TriggerPulseMs { get => Section.TriggerPulseMs; set { Section.TriggerPulseMs = Math.Clamp(value, 10, 1000); Dirty(); } }
    public int TriggerConfirmTimeoutMs { get => Section.TriggerConfirmTimeoutMs; set { Section.TriggerConfirmTimeoutMs = Math.Clamp(value, 100, 10000); Dirty(); } }
    public int TriggerArmTimeoutMs { get => Section.TriggerArmTimeoutMs; set { Section.TriggerArmTimeoutMs = Math.Clamp(value, 0, 3600000); Dirty(); } }
    public bool RequireSerialNumberBeforeStart { get => Section.RequireSerialNumberBeforeStart; set { Section.RequireSerialNumberBeforeStart = value; Dirty(); } }
    public int AfterCompletedActionIndex { get => (int)Section.AfterCompletedAction; set { Section.AfterCompletedAction = (ServoPressAfterCompletedAction)Math.Clamp(value, 0, 1); Dirty(); } }

    // ===== 6 补偿与物料检测 =====
    public bool PositionCompensationEnabled { get => Section.PositionCompensationEnabled; set { Section.PositionCompensationEnabled = value; Dirty(); } }
    public bool MaterialInspectionEnabled { get => Section.MaterialInspectionEnabled; set { Section.MaterialInspectionEnabled = value; OnPropertyChanged(nameof(MaterialInspectionHex)); Dirty(); RefreshMaterialIoRow(); } }
    public bool MaterialInspectionReverse { get => Section.MaterialInspectionReverse; set { Section.MaterialInspectionReverse = value; OnPropertyChanged(nameof(MaterialInspectionHex)); Dirty(); RefreshMaterialIoRow(); } }
    public int MaterialInspectionTerminal { get => Section.MaterialInspectionTerminal; set { Section.MaterialInspectionTerminal = value; OnPropertyChanged(nameof(MaterialInspectionHex)); Dirty(); RefreshMaterialIoRow(); } }
    public string MaterialInspectionHex => $"P5-91 = 0x{Section.MaterialInspectionRaw:X2}（00 禁用；Si3 正逻辑 03 / 负逻辑 13）";

    // ===== 9 压力校正 =====
    public bool CalibrationEnabled { get => Section.CalibrationEnabled; set { Section.CalibrationEnabled = value; Dirty(); } }

    // ===== 压机在线读取/写入 =====
    public ICommand ReadFromPressCommand { get; }
    public ICommand WriteToPressCommand { get; }
    public bool IsPressBusy { get => _pressBusy; private set { if (_pressBusy != value) { _pressBusy = value; OnPropertyChanged(); } } }
    public string PressStatusText { get => _pressStatusText; private set { if (_pressStatusText != value) { _pressStatusText = value; OnPropertyChanged(); } } }

    public void BindDeviceResolver(Func<IHardwareDevice?> resolver)
    {
        _deviceResolver = resolver;
        PressStatusText = resolver() is IServoPressDevice { Transport.IsConnected: true }
            ? "压机在线：可从压机读取参数，或把当前修改写入压机并回读校验。"
            : "压机未连接/未注册：仍可编辑并保存到本机配置。";
    }

    private IServoPressTransport? ResolveOnlineTransport()
    {
        IServoPressDevice? device = _deviceResolver?.Invoke() as IServoPressDevice;
        return device?.Transport is { IsConnected: true } transport ? transport : null;
    }

    public async Task ReadFromPressAsync()
    {
        if (IsPressBusy) return;
        IServoPressTransport? transport = ResolveOnlineTransport();
        if (transport is null) { PressStatusText = "压机未连接，无法读取"; return; }
        transport.ApplyTimingOptions(Section.ResponseTimeoutMs, Section.RetryCount);
        IsPressBusy = true;
        try
        {
            IReadOnlyList<string> errors = await _pressWriter.ReadDeviceSettingsAsync(transport, Section, null).ConfigureAwait(false);
            RebuildRows();
            RaiseAll();
            RefreshUnits();
            _changed?.Invoke();
            PressStatusText = errors.Count == 0
                ? $"已从压机读取全部参数（{DateTime.Now:HH:mm:ss}）"
                : $"读取部分失败：{string.Join("；", errors.Take(3))}";
        }
        catch (Exception ex)
        {
            PressStatusText = $"读取失败：{ex.Message}";
        }
        finally { IsPressBusy = false; }
    }

    public async Task WriteToPressAsync()
    {
        if (IsPressBusy) return;
        IServoPressTransport? transport = ResolveOnlineTransport();
        if (transport is null) { PressStatusText = "压机未连接，无法写入"; return; }
        IReadOnlyList<string> errors = Validate();
        if (errors.Count > 0)
        {
            PressStatusText = "校验未通过，未写入：" + string.Join("；", errors.Take(3));
            return;
        }
        transport.ApplyTimingOptions(Section.ResponseTimeoutMs, Section.RetryCount);
        IsPressBusy = true;
        try
        {
            ServoPressDownloadReport report = await _pressWriter.WriteDeviceSettingsAsync(transport, Section, null, force: false).ConfigureAwait(false);
            if (!report.Succeeded)
            {
                PressStatusText = "写入失败：" + string.Join("；", report.Errors.Take(3))
                    + (report.ServoDisabledForWrite ? "（写入前已自动断开压机使能，当前保持断开）" : string.Empty);
                return;
            }
            IReadOnlyList<string> mismatches = await _pressWriter.VerifyDeviceSettingsAsync(transport, Section, null).ConfigureAwait(false);
            string status = mismatches.Count == 0
                ? $"已写入压机并回读一致（写入 {report.Registers} 个寄存器，{DateTime.Now:HH:mm:ss}）"
                : $"写入完成但回读不一致：{string.Join("；", mismatches.Take(3))}";
            if (report.ServoDisabledForWrite)
            {
                status += report.ServoEnableRestored
                    ? "；写前已自动断开使能，写后已恢复软件使能"
                    : report.RequiresPowerCycle
                        ? "；写前已自动断开使能，当前保持断开，请断电重启后再使能"
                        : "；写前已自动断开使能，当前保持断开";
            }
            if (report.RequiresPowerCycle)
            {
                string names = string.Join("、", report.PowerCycleCodes.Select(code =>
                {
                    ServoPressRegisterDescriptor? d = ServoPressRegisterCatalog.Find(code);
                    return d is null ? code : $"{code} {d.DisplayName}";
                }));
                status += $"；以下参数需断电重启后生效：{names}";
            }
            PressStatusText = status;
        }
        catch (Exception ex)
        {
            PressStatusText = $"写入失败：{ex.Message}";
        }
        finally { IsPressBusy = false; }
    }

    // ===== 生命周期/校验 =====

    public ServoPressStationSettingsPanelViewModel()
    {
        ReadFromPressCommand = new AsyncPanelCommand(ReadFromPressAsync);
        WriteToPressCommand = new AsyncPanelCommand(WriteToPressAsync);
    }

    public void Load(string parametersJson, Action changed)
    {
        _changed = changed;
        _pressWriter.ResetCache();
        Section = Parse(parametersJson);
        Section.Normalize();
        RebuildRows();
        RaiseAll();
    }

    public string WriteTo()
    {
        Section.Normalize();
        return JsonSerializer.Serialize(Section);
    }

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        foreach (ServoPressSettingRowViewModel row in _allRows)
        {
            if (!row.IsValid && row.ParseError is { } err) errors.Add($"{row.Code} {row.DisplayName}：{err}");
        }
        foreach (ServoPressCalibrationRowViewModel row in _calibration)
        {
            if (!row.IsValid && row.Error is { } err) errors.Add($"校正点 {row.Index}：{err}");
        }
        foreach (ServoPressCompensationRowViewModel row in _compensation)
        {
            if (!row.IsValid && row.Error is { } err) errors.Add($"位置补偿 {row.Index}：{err}");
        }
        errors.AddRange(Section.Validate());
        return errors;
    }

    public void MarkChanged() => _changed?.Invoke();

    private void Dirty()
    {
        _changed?.Invoke();
        OnPropertyChanged();
    }

    private void OnUnitChanged()
    {
        RefreshUnits();
    }

    private void RefreshUnits()
    {
        ServoPressUnitContext.Update(Section);
        foreach (ServoPressSettingRowViewModel row in _allRows) row.Refresh();
        foreach (ServoPressCalibrationRowViewModel row in _calibration) row.Refresh();
        foreach (ServoPressCompensationRowViewModel row in _compensation) row.Refresh();
        OnPropertyChanged(nameof(UnitPreviewText));
    }

    private void RefreshTriggerRows()
    {
        foreach (ServoPressSettingRowViewModel row in TriggerRows) row.Refresh();
    }

    private void RefreshMaterialIoRow()
    {
        ServoPressSettingRowViewModel? row = IoRows.FirstOrDefault(r => r.Code == "P5-91");
        row?.Refresh();
    }

    private void RebuildRows()
    {
        MechanicalRows.Clear(); SensorRows.Clear(); LimitRows.Clear(); IoRows.Clear();
        TriggerRows.Clear(); ClosedLoopRows.Clear(); CalibrationRows.Clear(); CompensationRows.Clear();
        _allRows.Clear(); _calibration.Clear(); _compensation.Clear();

        foreach (ServoPressRegisterDescriptor d in ServoPressRegisterCatalog.All)
        {
            if (d.Code is "G0-02") continue; // 运行指令触发方式由软件触发模式联动，不直接手改
            if (d.Category == ServoPressSettingCategory.Calibration)
            {
                if (d.Code == "G1-00") continue; // 校正使能单独开关
                continue;
            }
            if (d.Category == ServoPressSettingCategory.CompensationMaterial)
            {
                if (d.Code == "PA-00") continue; // 位置补偿开关单独开关
                continue;
            }

            bool hex = d.Category == ServoPressSettingCategory.IoMapping;
            ServoPressSettingRowViewModel row = new(d, Section, Dirty, hex);
            _allRows.Add(row);
            switch (d.Category)
            {
                case ServoPressSettingCategory.MechanicalHoming: MechanicalRows.Add(row); break;
                case ServoPressSettingCategory.SensorPressure: SensorRows.Add(row); break;
                case ServoPressSettingCategory.LimitSafety: LimitRows.Add(row); break;
                case ServoPressSettingCategory.IoMapping: IoRows.Add(row); break;
                case ServoPressSettingCategory.Trigger: TriggerRows.Add(row); break;
                case ServoPressSettingCategory.ClosedLoop: ClosedLoopRows.Add(row); break;
            }
        }

        for (int i = 1; i <= ServoPressPlcAddresses.CalibrationPointCount; i++)
        {
            ServoPressCalibrationRowViewModel row = new(i, Section, Dirty);
            CalibrationRows.Add(row);
            _calibration.Add(row);
        }

        for (int i = 1; i <= ServoPressPlcAddresses.CompensationPointCount; i++)
        {
            ServoPressCompensationRowViewModel row = new(i, Section, Dirty);
            CompensationRows.Add(row);
            _compensation.Add(row);
        }
    }

    private void RaiseAll()
    {
        foreach (string prop in new[]
        {
            nameof(Section), nameof(PrimaryInterfaceIndex), nameof(SecondaryPortEnabled), nameof(SecondaryInterfaceIndex),
            nameof(SecondaryPortName), nameof(SignalPollIntervalMs), nameof(CurveSampleRateHz), nameof(IdlePollIntervalMs),
            nameof(ArmedPollIntervalMs), nameof(ResultSettleMs), nameof(ResultSettleTimeoutMs), nameof(SignalDebounceMs),
            nameof(ResponseTimeoutMs), nameof(RetryCount), nameof(EnableDisableTimeoutMs), nameof(OfflineFailureThreshold),
            nameof(CurvePointLimit), nameof(PressureDecimals), nameof(PositionDecimals),
            nameof(PressureUnitModeIndex), nameof(IsCustomUnit), nameof(CustomPressureUnitName), nameof(CustomPressureUnitFactor),
            nameof(UnitPreviewText), nameof(TriggerModeIndex), nameof(IsSoftwareTriggerMode), nameof(TriggerModeWarningText), nameof(TriggerLogicIndex), nameof(IsDualIo),
            nameof(SecondTriggerSourceIndex), nameof(IsFunctionalSecond), nameof(SecondTriggerFunctionalBit),
            nameof(SecondTriggerRawInputIndex), nameof(TriggerDebounceMs), nameof(DualIoTimingWindowMs),
            nameof(TriggerPulseMs), nameof(TriggerConfirmTimeoutMs), nameof(TriggerArmTimeoutMs),
            nameof(RequireSerialNumberBeforeStart), nameof(AfterCompletedActionIndex), nameof(PositionCompensationEnabled),
            nameof(MaterialInspectionEnabled), nameof(MaterialInspectionReverse), nameof(MaterialInspectionTerminal),
            nameof(MaterialInspectionHex), nameof(CalibrationEnabled)
        })
        {
            OnPropertyChanged(prop);
        }
    }

    private static ServoPressStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return ServoPressStationSection.CreateDefault();
        try
        {
            return JsonSerializer.Deserialize<ServoPressStationSection>(json) ?? ServoPressStationSection.CreateDefault();
        }
        catch (JsonException)
        {
            return ServoPressStationSection.CreateDefault();
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private sealed class AsyncPanelCommand : ICommand
    {
        private readonly Func<Task> _execute;
        public AsyncPanelCommand(Func<Task> execute) => _execute = execute;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter)
        {
            try { await _execute().ConfigureAwait(true); }
            catch { /* 面板命令内部已捕获并显示状态 */ }
        }
    }
}
