// ============================================================================
//  文件：ServoPressSoftwareSettingRowViewModel.cs
//  说明：伺服压机硬件参数面板中的软件侧设置行（无寄存器地址）。
//        与 ServoPressSettingRowViewModel 共用 RegisterRowTemplate 的「一行一项」版式，
//        提供数值 / 开关 / 下拉 / 文本四种编辑控件与条件可用性（IsEnabled）。
//        值的读写委托给面板 VM 属性闭包，因此 Section 重载后仍指向最新配置。
// ============================================================================

using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AppFramework.Module.ServoPress.Setting;

/// <summary>软件侧设置行（数值/开关/下拉/文本，一行一项）。</summary>
public sealed class ServoPressSoftwareSettingRowViewModel : INotifyPropertyChanged
{
    private readonly Func<double>? _getNumber;
    private readonly Action<double>? _setNumber;
    private readonly Func<bool>? _getBool;
    private readonly Action<bool>? _setBool;
    private readonly Func<int>? _getChoice;
    private readonly Action<int>? _setChoice;
    private readonly Func<string>? _getText;
    private readonly Action<string>? _setText;
    private readonly Func<bool>? _isEnabledProvider;
    private bool _lastIsEnabled;

    private ServoPressSoftwareSettingRowViewModel(
        string displayName,
        string description,
        string unitLabel,
        string code,
        bool showNumber,
        bool showSwitch,
        bool showCombo,
        bool showText,
        IReadOnlyList<ServoPressSettingOption> options,
        Func<bool>? isEnabled,
        double minimum = 0,
        double maximum = 0,
        int decimals = 0,
        double increment = 1,
        Func<double>? getNumber = null,
        Action<double>? setNumber = null,
        Func<bool>? getBool = null,
        Action<bool>? setBool = null,
        Func<int>? getChoice = null,
        Action<int>? setChoice = null,
        Func<string>? getText = null,
        Action<string>? setText = null)
    {
        DisplayName = displayName;
        Description = description;
        UnitLabel = unitLabel;
        Code = code;
        ShowNumber = showNumber;
        ShowSwitch = showSwitch;
        ShowCombo = showCombo;
        ShowText = showText;
        Options = options;
        NumberMinimum = minimum;
        NumberMaximum = maximum;
        NumberDecimals = decimals;
        NumberIncrement = increment;
        _getNumber = getNumber;
        _setNumber = setNumber;
        _getBool = getBool;
        _setBool = setBool;
        _getChoice = getChoice;
        _setChoice = setChoice;
        _getText = getText;
        _setText = setText;
        _isEnabledProvider = isEnabled;
        _lastIsEnabled = isEnabled?.Invoke() ?? true;
    }

    public static ServoPressSoftwareSettingRowViewModel Number(
        string displayName,
        string description,
        string unitLabel,
        string code,
        Func<double> getter,
        Action<double> setter,
        double minimum,
        double maximum,
        int decimals,
        double increment,
        Func<bool>? isEnabled = null)
        => new(displayName, description, unitLabel, code,
            showNumber: true, showSwitch: false, showCombo: false, showText: false,
            options: Array.Empty<ServoPressSettingOption>(), isEnabled: isEnabled,
            minimum: minimum, maximum: maximum, decimals: decimals, increment: increment,
            getNumber: getter, setNumber: setter);

    public static ServoPressSoftwareSettingRowViewModel Switch(
        string displayName,
        string description,
        string code,
        Func<bool> getter,
        Action<bool> setter,
        Func<bool>? isEnabled = null)
        => new(displayName, description, string.Empty, code,
            showNumber: false, showSwitch: true, showCombo: false, showText: false,
            options: Array.Empty<ServoPressSettingOption>(), isEnabled: isEnabled,
            getBool: getter, setBool: setter);

    public static ServoPressSoftwareSettingRowViewModel Choice(
        string displayName,
        string description,
        string unitLabel,
        string code,
        IReadOnlyList<ServoPressSettingOption> options,
        Func<int> getter,
        Action<int> setter,
        Func<bool>? isEnabled = null)
        => new(displayName, description, unitLabel, code,
            showNumber: false, showSwitch: false, showCombo: true, showText: false,
            options: options, isEnabled: isEnabled,
            getChoice: getter, setChoice: setter);

    public static ServoPressSoftwareSettingRowViewModel Text(
        string displayName,
        string description,
        string code,
        Func<string> getter,
        Action<string> setter,
        Func<bool>? isEnabled = null)
        => new(displayName, description, string.Empty, code,
            showNumber: false, showSwitch: false, showCombo: false, showText: true,
            options: Array.Empty<ServoPressSettingOption>(), isEnabled: isEnabled,
            getText: getter, setText: setter);

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DisplayName { get; }
    public string Description { get; }
    public string UnitLabel { get; }
    public string Code { get; }
    public bool ShowNumber { get; }
    public bool ShowSwitch { get; }
    public bool ShowCombo { get; }
    public bool ShowText { get; }
    public IReadOnlyList<ServoPressSettingOption> Options { get; }
    public string? ParseError => null;
    public bool IsValid => true;
    public double NumberMinimum { get; }
    public double NumberMaximum { get; }
    public int NumberDecimals { get; }
    public double NumberIncrement { get; }
    public bool IsEnabled => _isEnabledProvider?.Invoke() ?? true;

    public double NumberValue
    {
        get => _getNumber?.Invoke() ?? 0;
        set
        {
            if (!double.IsFinite(value) || _setNumber is null) return;
            _setNumber(value);
            OnPropertyChanged();
        }
    }

    public bool BoolValue
    {
        get => _getBool?.Invoke() ?? false;
        set
        {
            if (_setBool is null) return;
            _setBool(value);
            OnPropertyChanged();
        }
    }

    public long? SelectedOptionValue
    {
        get => _getChoice?.Invoke();
        set
        {
            if (value.HasValue && _setChoice is not null)
            {
                _setChoice((int)value.Value);
            }
            OnPropertyChanged();
        }
    }

    public string ValueText
    {
        get => _getText?.Invoke() ?? string.Empty;
        set
        {
            if (_setText is null) return;
            _setText(value ?? string.Empty);
            OnPropertyChanged();
        }
    }

    /// <summary>配置重载/单位变化后整体刷新绑定值。</summary>
    public void Refresh()
    {
        _lastIsEnabled = IsEnabled;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(UnitLabel));
        OnPropertyChanged(nameof(NumberMinimum));
        OnPropertyChanged(nameof(NumberMaximum));
        OnPropertyChanged(nameof(NumberDecimals));
        OnPropertyChanged(nameof(NumberIncrement));
        OnPropertyChanged(nameof(NumberValue));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(SelectedOptionValue));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(ParseError));
        OnPropertyChanged(nameof(IsEnabled));
    }

    /// <summary>仅在可用性发生变化时通知（依赖项变化时调用）。</summary>
    public void RefreshEnabled()
    {
        bool enabled = IsEnabled;
        if (enabled == _lastIsEnabled)
        {
            return;
        }

        _lastIsEnabled = enabled;
        OnPropertyChanged(nameof(IsEnabled));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
