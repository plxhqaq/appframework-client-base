// ============================================================================
//  文件：ServoPressStationSettingsPanelViewModel.cs
//  说明：伺服压机硬件实例参数面板 ViewModel（6 页签，参数表 + 审计补入项全覆盖）。
//        实现 IHardwareParametersPanel，把 ServoPressInstanceConfig.ParametersJson 反序列化为
//        ServoPressStationSection；所有寄存器设置项由 ServoPressRegisterCatalog 生成行 VM，
//        保证「每个 UI 字段都有功能码/地址/默认值/范围」且不再出现假设置：
//          1 采集单位；2 机械安全（机械回原/传感器压力/限位安全）；3 IO 映射；
//          4 触发控制；5 补偿检测（PA 位置补偿 10 组 + P5-91 物料检测）；
//          6 闭环校正（位置全闭环 + 自动零漂 + 压力校正 G1 20 点）。
//        步序（H 区）不在此面板：步序属于档案段，随档案在档案设置页编辑。
// ============================================================================

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Service.Persistence;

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
        Action onChanged)
    {
        Descriptor = descriptor;
        _section = section;
        _onChanged = onChanged;
        InputKind = ServoPressSettingInputMetadata.ResolveKind(descriptor);
        _hexDisplay = InputKind == ServoPressSettingInputKind.IoMapping;
        IReadOnlyList<ServoPressSettingOption> options = ServoPressSettingInputMetadata.ResolveOptions(descriptor, InputKind);
        if (options.Count > 0)
        {
            long raw = section.GetPressValue(descriptor.Code);
            if (!options.Any(option => option.Value == raw))
            {
                List<ServoPressSettingOption> extended = [.. options];
                string unknown = _hexDisplay ? $"0x{raw:X2} · 未定义" : $"{raw} · 未定义";
                extended.Add(new ServoPressSettingOption(raw, unknown));
                options = extended;
            }
        }
        Options = options;
        _text = Format();
    }

    public ServoPressRegisterDescriptor Descriptor { get; }
    public ServoPressSettingInputKind InputKind { get; }
    public bool ShowNumber => InputKind == ServoPressSettingInputKind.Number;
    public bool ShowSwitch => InputKind == ServoPressSettingInputKind.Switch;
    public bool ShowCombo => InputKind is ServoPressSettingInputKind.Enum or ServoPressSettingInputKind.IoMapping;
    public bool ShowText => false;
    public IReadOnlyList<ServoPressSettingOption> Options { get; }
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
                NotifyTypedProperties();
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

    /// <summary>寄存器行恒可编辑（模板统一绑定 IsEnabled）。</summary>
    public bool IsEnabled => true;

    public double NumberMinimum => Descriptor.IsPressure
        ? _section.UnitConverter.FromKg(Descriptor.MinValue)
        : Descriptor.MinValue * Descriptor.Scale;

    public double NumberMaximum => Descriptor.IsPressure
        ? _section.UnitConverter.FromKg(Descriptor.MaxValue)
        : Descriptor.MaxValue * Descriptor.Scale;

    public int NumberDecimals => Descriptor.IsPressure
        ? _section.PressureDecimals
        : Descriptor.Scale switch
        {
            1.0 => 0,
            >= 0.1 => 1,
            _ => 2,
        };

    public double NumberIncrement
    {
        get
        {
            if (Descriptor.IsPressure)
            {
                return NumberDecimals > 0 ? Math.Round(Math.Pow(10, -Math.Min(NumberDecimals, 2)), 6) : 1;
            }

            return Descriptor.Scale != 1.0 ? Descriptor.Scale : 1;
        }
    }

    public double NumberValue
    {
        get
        {
            long raw = _section.GetPressValue(Descriptor.Code);
            return Descriptor.IsPressure ? _section.UnitConverter.FromKg(raw) : raw * Descriptor.Scale;
        }
        set
        {
            if (!double.IsFinite(value)) return;
            long raw = Descriptor.IsPressure
                ? (long)Math.Round(_section.UnitConverter.ToKg(value), MidpointRounding.AwayFromZero)
                : (long)Math.Round(value / Descriptor.Scale, MidpointRounding.AwayFromZero);
            ApplyTypedRaw(raw);
        }
    }

    public bool BoolValue
    {
        get => _section.GetPressValue(Descriptor.Code) != 0;
        set => ApplyTypedRaw(value ? 1 : 0);
    }

    public long? SelectedOptionValue
    {
        get
        {
            long raw = _section.GetPressValue(Descriptor.Code);
            return Options.Any(option => option.Value == raw) ? raw : null;
        }
        set
        {
            if (value.HasValue) ApplyTypedRaw(value.Value);
        }
    }

    public void Refresh()
    {
        _text = ParseError is null ? Format() : _text;
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(UnitLabel));
        NotifyTypedProperties();
    }

    private void ApplyTypedRaw(long raw)
    {
        raw = Math.Clamp(raw, Descriptor.MinValue, Descriptor.MaxValue);
        long current = _section.GetPressValue(Descriptor.Code);
        bool changed = current != raw;
        if (changed)
        {
            _section.SetPressValue(Descriptor.Code, raw);
        }
        bool hadError = ParseError is not null;
        if (hadError)
        {
            ParseError = null;
        }
        string formatted = Format();
        if (!string.Equals(_text, formatted, StringComparison.Ordinal))
        {
            _text = formatted;
            OnPropertyChanged(nameof(ValueText));
        }
        if (changed || hadError)
        {
            NotifyTypedProperties();
        }
        if (changed)
        {
            _onChanged();
        }
    }

    private void NotifyTypedProperties()
    {
        OnPropertyChanged(nameof(NumberValue));
        OnPropertyChanged(nameof(NumberMinimum));
        OnPropertyChanged(nameof(NumberMaximum));
        OnPropertyChanged(nameof(NumberDecimals));
        OnPropertyChanged(nameof(NumberIncrement));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(SelectedOptionValue));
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
    public string DisplayName => $"第 {Index} 点";
    public string Description => "设定压力 / 实测压力（按当前显示单位输入，内部 kg 整数）";
    public string UnitLabel => _section.UnitConverter.UnitName;
    public double SetPressureMinimum => _section.UnitConverter.FromKg(int.MinValue);
    public double SetPressureMaximum => _section.UnitConverter.FromKg(int.MaxValue);
    public double ActualPressureMinimum => SetPressureMinimum;
    public double ActualPressureMaximum => SetPressureMaximum;
    public int PressureDecimals => Math.Clamp(_section.PressureDecimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);
    public double PressureIncrement => PressureDecimals > 0
        ? Math.Round(Math.Pow(10, -Math.Min(PressureDecimals, 2)), 6)
        : 1;
    public string? Error { get => _error; private set { if (_error != value) { _error = value; OnPropertyChanged(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;

    public double SetPressureValue
    {
        get
        {
            (int set, _) = _section.GetCalibrationPoint(Index - 1);
            return _section.UnitConverter.FromKg(set);
        }
        set
        {
            if (!double.IsFinite(value)) return;
            int kg = ServoPressUnitConverter.ToPressIntegerKg(_section.UnitConverter.ToKg(value));
            (_, int actual) = _section.GetCalibrationPoint(Index - 1);
            _section.SetCalibrationPoint(Index - 1, kg, actual);
            _setText = _section.UnitConverter.FormatFromKg(kg);
            Error = null;
            OnPropertyChanged(nameof(SetPressureValue));
            OnPropertyChanged(nameof(SetPressureText));
            _onChanged();
        }
    }

    public double ActualPressureValue
    {
        get
        {
            (_, int actual) = _section.GetCalibrationPoint(Index - 1);
            return _section.UnitConverter.FromKg(actual);
        }
        set
        {
            if (!double.IsFinite(value)) return;
            int kg = ServoPressUnitConverter.ToPressIntegerKg(_section.UnitConverter.ToKg(value));
            (int set, _) = _section.GetCalibrationPoint(Index - 1);
            _section.SetCalibrationPoint(Index - 1, set, kg);
            _actualText = _section.UnitConverter.FormatFromKg(kg);
            Error = null;
            OnPropertyChanged(nameof(ActualPressureValue));
            OnPropertyChanged(nameof(ActualPressureText));
            _onChanged();
        }
    }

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
                OnPropertyChanged(nameof(SetPressureValue));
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
                OnPropertyChanged(nameof(ActualPressureValue));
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
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(UnitLabel));
        OnPropertyChanged(nameof(SetPressureMinimum));
        OnPropertyChanged(nameof(SetPressureMaximum));
        OnPropertyChanged(nameof(ActualPressureMinimum));
        OnPropertyChanged(nameof(ActualPressureMaximum));
        OnPropertyChanged(nameof(PressureDecimals));
        OnPropertyChanged(nameof(PressureIncrement));
        OnPropertyChanged(nameof(SetPressureValue));
        OnPropertyChanged(nameof(ActualPressureValue));
        OnPropertyChanged(nameof(SetPressureText));
        OnPropertyChanged(nameof(ActualPressureText));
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
    public string DisplayName => $"第 {Index} 组";
    public string Description => "压力阈值（按显示单位）与位置补偿值（mm）；地址：阈值 2561+4(n-1)，补偿值 2563+4(n-1)";
    public string ThresholdUnitLabel => _section.UnitConverter.UnitName;
    public double ThresholdMinimum => _section.UnitConverter.FromKg(int.MinValue);
    public double ThresholdMaximum => _section.UnitConverter.FromKg(int.MaxValue);
    public int ThresholdDecimals => Math.Clamp(_section.PressureDecimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);
    public double ThresholdIncrement => ThresholdDecimals > 0
        ? Math.Round(Math.Pow(10, -Math.Min(ThresholdDecimals, 2)), 6)
        : 1;
    public double PositionMinimum => int.MinValue / 100.0;
    public double PositionMaximum => int.MaxValue / 100.0;
    public const int PositionDecimalsValue = 2;
    public const double PositionIncrement = 0.01;
    public string? Error { get => _error; private set { if (_error != value) { _error = value; OnPropertyChanged(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;

    public double ThresholdValue
    {
        get
        {
            (int threshold, _) = _section.GetCompensationPoint(Index);
            return _section.UnitConverter.FromKg(threshold);
        }
        set
        {
            if (!double.IsFinite(value)) return;
            int kg = ServoPressUnitConverter.ToPressIntegerKg(_section.UnitConverter.ToKg(value));
            (_, int pos) = _section.GetCompensationPoint(Index);
            _section.SetCompensationPoint(Index, kg, pos);
            _thresholdText = _section.UnitConverter.FormatFromKg(kg);
            Error = null;
            OnPropertyChanged(nameof(ThresholdValue));
            OnPropertyChanged(nameof(ThresholdText));
            _onChanged();
        }
    }

    public double PositionValue
    {
        get
        {
            (_, int pos) = _section.GetCompensationPoint(Index);
            return pos / 100.0;
        }
        set
        {
            if (!double.IsFinite(value)) return;
            int hundredth = (int)Math.Round(value * 100.0, MidpointRounding.AwayFromZero);
            (int threshold, _) = _section.GetCompensationPoint(Index);
            _section.SetCompensationPoint(Index, threshold, hundredth);
            _positionText = (hundredth / 100.0).ToString("F2");
            Error = null;
            OnPropertyChanged(nameof(PositionValue));
            OnPropertyChanged(nameof(PositionValueText));
            _onChanged();
        }
    }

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
                OnPropertyChanged(nameof(ThresholdValue));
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
                OnPropertyChanged(nameof(PositionValue));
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
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(ThresholdUnitLabel));
        OnPropertyChanged(nameof(ThresholdMinimum));
        OnPropertyChanged(nameof(ThresholdMaximum));
        OnPropertyChanged(nameof(ThresholdDecimals));
        OnPropertyChanged(nameof(ThresholdIncrement));
        OnPropertyChanged(nameof(ThresholdValue));
        OnPropertyChanged(nameof(PositionValue));
        OnPropertyChanged(nameof(ThresholdText));
        OnPropertyChanged(nameof(PositionValueText));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>伺服压机硬件实例参数面板 ViewModel（6 页签）。</summary>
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
    public IReadOnlyList<string> TriggerModeOptions { get; } = ["软件触发（默认）", "混合触发", "IO 触发"];
    public IReadOnlyList<string> TriggerLogicOptions { get; } = ["普通触发（启动运行）", "双 IO 触发（启动运行 + 第二触发点）"];
    public IReadOnlyList<string> SecondTriggerSourceOptions { get; } = ["功能输入位 U5-17", "物理输入端子 U5-15"];
    public IReadOnlyList<string> AfterCompletedOptions { get; } = ["不自动动作（操作员复位）", "自动复位回原"];
    public IReadOnlyList<string> FunctionalInputBitOptions { get; } =
    [
        "0 伺服使能", "1 启动运行", "2 暂停", "3 急停", "4 复位回原", "5 手自动切换", "6 正向点动",
        "7 反向点动", "8 安全光幕", "9 原点信号（默认）", "10 上限位", "11 下限位", "12 报警清除", "13 物料检测"
    ];

    // ===== 6 页签寄存器行集合 =====
    public ObservableCollection<ServoPressSettingRowViewModel> MechanicalRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> SensorRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> LimitRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> IoRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> TriggerRows { get; } = [];
    public ObservableCollection<ServoPressSettingRowViewModel> ClosedLoopRows { get; } = [];
    public ObservableCollection<ServoPressCalibrationRowViewModel> CalibrationRows { get; } = [];
    public ObservableCollection<ServoPressCompensationRowViewModel> CompensationRows { get; } = [];

    // ===== 6 页签软件侧设置行（与寄存器行共用一行一项模板） =====
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> ConnectionSettingRows { get; } = [];
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> UnitSettingRows { get; } = [];
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> TriggerSettingRows { get; } = [];
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> AutoZeroSettingRows { get; } = [];
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> CompensationToggleRows { get; } = [];
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> MaterialInspectionRows { get; } = [];
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> CalibrationToggleRows { get; } = [];
    public ObservableCollection<ServoPressSoftwareSettingRowViewModel> BuzzerSettingRows { get; } = [];

    private readonly List<ServoPressSettingRowViewModel> _allRows = [];
    private readonly List<ServoPressCalibrationRowViewModel> _calibration = [];
    private readonly List<ServoPressCompensationRowViewModel> _compensation = [];
    private readonly List<ServoPressSoftwareSettingRowViewModel> _softwareRows = [];

    // ===== 采集单位：连接/采集与单位（软件侧） =====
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
    public int PressureDecimals { get => Section.PressureDecimals; set { Section.PressureDecimals = Math.Clamp(value, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces); Dirty(); RefreshUnits(); } }
    public int PositionDecimals { get => Section.PositionDecimals; set { Section.PositionDecimals = Math.Clamp(value, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces); Dirty(); } }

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

    // ===== 触发控制：触发与软件触发 =====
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
    public bool AutoZeroDriftEnabled { get => Section.AutoZeroDriftEnabled; set { Section.AutoZeroDriftEnabled = value; Dirty(); } }
    public int AutoZeroDriftDelayMs { get => Section.AutoZeroDriftDelayMs; set { Section.AutoZeroDriftDelayMs = Math.Clamp(value, 0, 600000); Dirty(); } }

    // ===== NG 蜂鸣器：输出点选项索引 0 = 未启用，1..N 对应 ServoPressStationSection.NgBuzzerOutputCodes =====
    public int NgBuzzerOutputIndex
    {
        get
        {
            IReadOnlyList<string> codes = ServoPressStationSection.NgBuzzerOutputCodes;
            for (int i = 0; i < codes.Count; i++)
            {
                if (string.Equals(codes[i], Section.NgBuzzerOutputCode, StringComparison.Ordinal))
                {
                    return i + 1;
                }
            }
            return 0;
        }
        set
        {
            IReadOnlyList<string> codes = ServoPressStationSection.NgBuzzerOutputCodes;
            Section.NgBuzzerOutputCode = value >= 1 && value <= codes.Count ? codes[value - 1] : string.Empty;
            Dirty();
        }
    }
    public int NgBuzzerDurationMs { get => Section.NgBuzzerDurationMs; set { Section.NgBuzzerDurationMs = Math.Clamp(value, 100, 60000); Dirty(); } }

    // ===== 6 补偿与物料检测 =====
    public bool PositionCompensationEnabled { get => Section.PositionCompensationEnabled; set { Section.PositionCompensationEnabled = value; Dirty(); } }
    public bool MaterialInspectionEnabled { get => Section.MaterialInspectionEnabled; set { Section.MaterialInspectionEnabled = value; OnPropertyChanged(nameof(MaterialInspectionHex)); Dirty(); RefreshMaterialIoRow(); } }
    public bool MaterialInspectionReverse { get => Section.MaterialInspectionReverse; set { Section.MaterialInspectionReverse = value; OnPropertyChanged(nameof(MaterialInspectionHex)); Dirty(); RefreshMaterialIoRow(); } }
    public int MaterialInspectionTerminal { get => Section.MaterialInspectionTerminal; set { Section.MaterialInspectionTerminal = value; OnPropertyChanged(nameof(MaterialInspectionHex)); Dirty(); RefreshMaterialIoRow(); } }
    public string MaterialInspectionHex => $"P5-91 = 0x{Section.MaterialInspectionRaw:X2}（00 禁用；Si3 正逻辑 03 / 负逻辑 13）";

    // ===== 闭环校正：压力校正 =====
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
        BuildSoftwareRows();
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
        RefreshSoftwareRowStates();
    }

    private void RefreshUnits()
    {
        // 全局 ServoPressUnitContext 唯一写入方是运行时段加载（ServoPressContext.LoadStationSection）：
        // 面板只刷新自身行与预览，保存热应用后主页/步序列/元数据随 Changed 事件统一切到新单位。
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

            ServoPressSettingRowViewModel row = new(d, Section, Dirty);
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

    private static IReadOnlyList<ServoPressSettingOption> ToOptionList(IReadOnlyList<string> labels)
        => labels.Select((label, index) => new ServoPressSettingOption(index, label)).ToArray();

    private void BuildSoftwareRows()
    {
        // ----- 采集单位：连接／采集（软件侧） -----
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "运行态信号轮询周期", "运行态信号周期（默认 20ms = 50Hz；范围 10..1000ms）", "ms", string.Empty,
            () => SignalPollIntervalMs, value => SignalPollIntervalMs = (int)Math.Round(value), 10, 1000, 0, 5));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "曲线目标采样率", "曲线目标采样频率（默认 100Hz；范围 1..250Hz）", "Hz", string.Empty,
            () => CurveSampleRateHz, value => CurveSampleRateHz = (int)Math.Round(value), 1, 250, 0, 5));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "待机轮询周期", "待机/未武装监督轮询周期（默认 200ms）", "ms", string.Empty,
            () => IdlePollIntervalMs, value => IdlePollIntervalMs = (int)Math.Round(value), 50, 2000, 0, 50));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "武装轮询周期", "武装等待触发期轮询周期（默认 33ms）", "ms", string.Empty,
            () => ArmedPollIntervalMs, value => ArmedPollIntervalMs = (int)Math.Round(value), 10, 500, 0, 1));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "结果稳态窗口", "结果块稳态读取窗口（默认 500ms；0 = 不等待）", "ms", string.Empty,
            () => ResultSettleMs, value => ResultSettleMs = (int)Math.Round(value), 0, 5000, 0, 50));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "稳态读取超时", "结果稳态读取最长等待（默认 5000ms）", "ms", string.Empty,
            () => ResultSettleTimeoutMs, value => ResultSettleTimeoutMs = (int)Math.Round(value), 100, 30000, 0, 100));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "交互信号防抖", "状态/NG/OK/完成/报警等交互信号连续稳定该时长才采信（默认 100ms）", "ms", string.Empty,
            () => SignalDebounceMs, value => SignalDebounceMs = (int)Math.Round(value), 0, 2000, 0, 10));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "单事务响应超时", "单次 Modbus 事务响应超时（默认 300ms）", "ms", string.Empty,
            () => ResponseTimeoutMs, value => ResponseTimeoutMs = (int)Math.Round(value), 50, 2000, 0, 10));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "幂等读重试次数", "读取失败重试次数（默认 2；0..5）", "次", string.Empty,
            () => RetryCount, value => RetryCount = (int)Math.Round(value), 0, 5, 0, 1));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "断使能等待超时", "写入设备参数前等待压机断开使能的超时（默认 2000ms）", "ms", string.Empty,
            () => EnableDisableTimeoutMs, value => EnableDisableTimeoutMs = (int)Math.Round(value), 200, 10000, 0, 100));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "连续失败离线阈值", "连续通讯失败达到该次数判定离线（默认 3）", "次", string.Empty,
            () => OfflineFailureThreshold, value => OfflineFailureThreshold = (int)Math.Round(value), 1, 20, 0, 1));
        AddSoftwareRow(ConnectionSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "曲线原始点上限", "单次测试曲线原始点缓存上限（默认 200000）", "点", string.Empty,
            () => CurvePointLimit, value => CurvePointLimit = (int)Math.Round(value), 1000, 1000000, 0, 1000));

        // ----- 采集单位：压力显示单位 -----
        AddSoftwareRow(UnitSettingRows, ServoPressSoftwareSettingRowViewModel.Choice(
            "显示单位", "内部基准 kg；N 固定 1kg = 9.80665N；自定义 = kg × 系数", string.Empty, string.Empty,
            ToOptionList(PressureUnitModeOptions), () => PressureUnitModeIndex, value => PressureUnitModeIndex = value));
        AddSoftwareRow(UnitSettingRows, ServoPressSoftwareSettingRowViewModel.Text(
            "自定义单位名称", "显示单位选择“自定义”时必填", string.Empty,
            () => CustomPressureUnitName, value => CustomPressureUnitName = value, () => IsCustomUnit));
        AddSoftwareRow(UnitSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "自定义单位换算系数", "1 kg = ? 自定义单位（范围 0.000001..1000000）", "单位/kg", string.Empty,
            () => CustomPressureUnitFactor, value => CustomPressureUnitFactor = value, 0.000001, 1000000, 6, 0.1,
            () => IsCustomUnit));
        AddSoftwareRow(UnitSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "压力显示小数位", "压力数值界面显示小数位（0..20，默认 1；与档案浮点数精度同量程）", "位", string.Empty,
            () => PressureDecimals, value => PressureDecimals = (int)Math.Round(value), SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces, 0, 1));
        AddSoftwareRow(UnitSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "位置显示小数位", "位置数值界面显示小数位（0..20，默认 2；与档案浮点数精度同量程）", "位", string.Empty,
            () => PositionDecimals, value => PositionDecimals = (int)Math.Round(value), SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces, 0, 1));

        // ----- 触发控制：触发与软件触发 -----
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Choice(
            "触发模式", "软件触发写 G0-02=1/G0-03=0；混合=2；IO=0。切换离开软件触发需确认", string.Empty, "G0-02",
            ToOptionList(TriggerModeOptions), () => TriggerModeIndex, value => TriggerModeIndex = value));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Choice(
            "软件触发逻辑", "普通触发或双 IO 触发（启动运行 + 第二触发点）", string.Empty, string.Empty,
            ToOptionList(TriggerLogicOptions), () => TriggerLogicIndex, value => TriggerLogicIndex = value));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Choice(
            "双 IO 第二触发点来源", "双 IO 触发时第二触发点的信号来源", string.Empty, string.Empty,
            ToOptionList(SecondTriggerSourceOptions), () => SecondTriggerSourceIndex, value => SecondTriggerSourceIndex = value,
            () => IsDualIo));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Choice(
            "第二触发点功能输入位", "功能输入位（U5-17 bit 0..13；默认 9 = 原点信号）", "bit", string.Empty,
            ToOptionList(FunctionalInputBitOptions), () => SecondTriggerFunctionalBit, value => SecondTriggerFunctionalBit = value,
            () => IsDualIo && IsFunctionalSecond));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "第二触发点物理端子", "物理输入端子 SI1..SI12（默认 1）", "SI", string.Empty,
            () => SecondTriggerRawInputIndex, value => SecondTriggerRawInputIndex = (int)Math.Round(value), 1, 12, 0, 1,
            () => IsDualIo && !IsFunctionalSecond));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "软件触发输入防抖", "软件触发输入信号防抖时间（默认 100ms）", "ms", string.Empty,
            () => TriggerDebounceMs, value => TriggerDebounceMs = (int)Math.Round(value), 0, 2000, 0, 10));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "双 IO 同步窗口", "两触发输入均在窗口内激活才有效（默认 300ms）", "ms", string.Empty,
            () => DualIoTimingWindowMs, value => DualIoTimingWindowMs = (int)Math.Round(value), 0, 5000, 0, 50));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "F3/F4 触发脉宽", "触发脉冲宽度（默认 50ms）", "ms", string.Empty,
            () => TriggerPulseMs, value => TriggerPulseMs = (int)Math.Round(value), 10, 1000, 0, 10));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "触发确认超时", "触发写入后等待压机进入运行/状态的确认超时（默认 2000ms）", "ms", string.Empty,
            () => TriggerConfirmTimeoutMs, value => TriggerConfirmTimeoutMs = (int)Math.Round(value), 100, 10000, 0, 100));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "武装等待超时", "等待启动信号超时（默认 60000ms；0 = 不限时）", "ms", string.Empty,
            () => TriggerArmTimeoutMs, value => TriggerArmTimeoutMs = (int)Math.Round(value), 0, 3600000, 0, 1000));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Choice(
            "测试完成后动作", "测试完成后的自动动作（默认不自动动作，由操作员复位）", string.Empty, string.Empty,
            ToOptionList(AfterCompletedOptions), () => AfterCompletedActionIndex, value => AfterCompletedActionIndex = value));
        AddSoftwareRow(TriggerSettingRows, ServoPressSoftwareSettingRowViewModel.Switch(
            "软件触发前校验序列号", "软件触发前必须校验序列号/许可；切换混合/IO 触发时不可用", string.Empty,
            () => RequireSerialNumberBeforeStart, value => RequireSerialNumberBeforeStart = value,
            () => IsSoftwareTriggerMode));

        // ----- NG 蜂鸣器：总结果 NG 进完成态强制触发输出点、到时写回原值 -----
        string[] buzzerOptions = new string[ServoPressStationSection.NgBuzzerOutputCodes.Count + 1];
        buzzerOptions[0] = "未启用";
        for (int i = 0; i < ServoPressStationSection.NgBuzzerOutputCodes.Count; i++)
        {
            string code = ServoPressStationSection.NgBuzzerOutputCodes[i];
            buzzerOptions[i + 1] = $"{code}（{ServoPressRegisterCatalog.Find(code)?.DisplayName ?? code}）";
        }
        AddSoftwareRow(BuzzerSettingRows, ServoPressSoftwareSettingRowViewModel.Choice(
            "NG 蜂鸣器输出点", "总结果 NG 进入完成态时，向所选 P5 输出功能寄存器写 0x10（始终有效）强制触发蜂鸣，到时后写回原值；异常中止不触发。", string.Empty, string.Empty,
            ToOptionList(buzzerOptions), () => NgBuzzerOutputIndex, value => NgBuzzerOutputIndex = value));
        AddSoftwareRow(BuzzerSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "NG 蜂鸣时长", "强制触发保持时间（默认 1000ms；范围 100..60000ms）", "ms", "P5-97..108",
            () => NgBuzzerDurationMs, value => NgBuzzerDurationMs = (int)Math.Round(value), 100, 60000, 0, 100,
            () => NgBuzzerOutputIndex > 0));

        // ----- 闭环校正：运行结束后延迟自动零漂校正 -----
        AddSoftwareRow(AutoZeroSettingRows, ServoPressSoftwareSettingRowViewModel.Switch(
            "运行结束后自动零漂校正", "测试完成进入完成态后，延迟指定时间自动执行一次零漂校正（F3-09）；离开完成态/停机自动取消", "F3-09",
            () => AutoZeroDriftEnabled, value => AutoZeroDriftEnabled = value));
        AddSoftwareRow(AutoZeroSettingRows, ServoPressSoftwareSettingRowViewModel.Number(
            "自动零漂校正延迟时间", "默认 3000ms；0 = 测试完成后立即执行", "ms", "F3-09",
            () => AutoZeroDriftDelayMs, value => AutoZeroDriftDelayMs = (int)Math.Round(value), 0, 600000, 0, 100,
            () => AutoZeroDriftEnabled));

        // ----- 补偿检测：位置补偿开关 / 物料检测 -----
        AddSoftwareRow(CompensationToggleRows, ServoPressSoftwareSettingRowViewModel.Switch(
            "启用位置补偿", "PA-00=1；下方 10 组按压力阈值生效", "PA-00",
            () => PositionCompensationEnabled, value => PositionCompensationEnabled = value));
        AddSoftwareRow(MaterialInspectionRows, ServoPressSoftwareSettingRowViewModel.Switch(
            "启用物料检测", "P5-91（地址 1371 / 0x55B）；禁用 0x00；启用 Si3 正逻辑 0x03 / 负逻辑 0x13", "P5-91",
            () => MaterialInspectionEnabled, value => MaterialInspectionEnabled = value));
        AddSoftwareRow(MaterialInspectionRows, ServoPressSoftwareSettingRowViewModel.Switch(
            "逻辑取反（负逻辑/常闭）", "启用后使用负逻辑编码（P5-91 高位 0x10）", "P5-91",
            () => MaterialInspectionReverse, value => MaterialInspectionReverse = value));
        AddSoftwareRow(MaterialInspectionRows, ServoPressSoftwareSettingRowViewModel.Number(
            "物料检测输入端子", "输入端子 Si1..Si12（默认 Si3）；U5-17 bit13 为物料检测输入功能状态，NG/故障码 51 为无物料", "Si", "P5-91",
            () => MaterialInspectionTerminal, value => MaterialInspectionTerminal = (int)Math.Round(value), 1, 12, 0, 1));

        // ----- 闭环校正：压力校正开关 -----
        AddSoftwareRow(CalibrationToggleRows, ServoPressSoftwareSettingRowViewModel.Switch(
            "启用传感器插补校准", "G1-00=1；启用前要求 20 点设定压力从小到大排列、最后一点 ≥ 传感器额定压力，并先完成零漂校正", "G1-00",
            () => CalibrationEnabled, value => CalibrationEnabled = value));
    }

    private void AddSoftwareRow(
        ObservableCollection<ServoPressSoftwareSettingRowViewModel> collection,
        ServoPressSoftwareSettingRowViewModel row)
    {
        collection.Add(row);
        _softwareRows.Add(row);
    }

    private void RaiseAll()
    {
        foreach (string prop in new[]
        {
            nameof(Section), nameof(SignalPollIntervalMs), nameof(CurveSampleRateHz), nameof(IdlePollIntervalMs),
            nameof(ArmedPollIntervalMs), nameof(ResultSettleMs), nameof(ResultSettleTimeoutMs), nameof(SignalDebounceMs),
            nameof(ResponseTimeoutMs), nameof(RetryCount), nameof(EnableDisableTimeoutMs), nameof(OfflineFailureThreshold),
            nameof(CurvePointLimit), nameof(PressureDecimals), nameof(PositionDecimals),
            nameof(PressureUnitModeIndex), nameof(IsCustomUnit), nameof(CustomPressureUnitName), nameof(CustomPressureUnitFactor),
            nameof(UnitPreviewText), nameof(TriggerModeIndex), nameof(IsSoftwareTriggerMode), nameof(TriggerModeWarningText), nameof(TriggerLogicIndex), nameof(IsDualIo),
            nameof(SecondTriggerSourceIndex), nameof(IsFunctionalSecond), nameof(SecondTriggerFunctionalBit),
            nameof(SecondTriggerRawInputIndex), nameof(TriggerDebounceMs), nameof(DualIoTimingWindowMs),
            nameof(TriggerPulseMs), nameof(TriggerConfirmTimeoutMs), nameof(TriggerArmTimeoutMs),
            nameof(RequireSerialNumberBeforeStart), nameof(AfterCompletedActionIndex),
            nameof(AutoZeroDriftEnabled), nameof(AutoZeroDriftDelayMs), nameof(PositionCompensationEnabled),
            nameof(NgBuzzerOutputIndex), nameof(NgBuzzerDurationMs),
            nameof(MaterialInspectionEnabled), nameof(MaterialInspectionReverse), nameof(MaterialInspectionTerminal),
            nameof(MaterialInspectionHex), nameof(CalibrationEnabled)
        })
        {
            OnPropertyChanged(prop);
        }

        foreach (ServoPressSoftwareSettingRowViewModel row in _softwareRows)
        {
            row.Refresh();
        }
    }

    private void RefreshSoftwareRowStates()
    {
        foreach (ServoPressSoftwareSettingRowViewModel row in _softwareRows)
        {
            row.RefreshEnabled();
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
