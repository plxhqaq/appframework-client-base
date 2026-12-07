using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Core.Internationalization;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.ResistanceTest.UI.ViewModels;

public class ResistanceTestProfileSectionEditorViewModel : INotifyPropertyChanged, IProfileSectionEditor, IDisposable
{
    private readonly ResistanceTestDefinition _definition;
    private Action? _changed;
    private ResistanceTestProfileSection _section;
    private int _channelCount;
    private int _triggerTimeoutMs;
    private double _compensation;
    private bool _disposed;

    protected ResistanceTestProfileSectionEditorViewModel(ResistanceTestDefinition definition)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _section = definition.CreateProfile();
        _channelCount = _section.ChannelCount;
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _compensation = _section.Compensation;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IModuleProfileSection? Section => _section;
    public string ModuleTitle => LanguageManager.Instance[_definition.DisplayNameKey];
    public ObservableCollection<ResistanceTestChannelRowViewModel> Channels { get; } = [];
    public IReadOnlyList<string> MeasurementFunctions { get; } = ["Cp", "Cs", "Lp", "Ls", "Z", "D", "Q"];
    public bool ShowLcr => _definition.EngineKind == ResistanceTestEngineKind.LcrSerial;
    public bool ShowKeithley => _definition.EngineKind == ResistanceTestEngineKind.Keithley2602
        && _section.EngineKind == ResistanceTestEngineKind.Keithley2602;
    public bool ShowTh2690 => _definition.SupportsEngineSelection && _section.EngineKind == ResistanceTestEngineKind.Th2690;
    public bool ShowEngineSelector => _definition.SupportsEngineSelection;
    public IReadOnlyList<ResistanceTestEditorOption<ResistanceTestEngineKind>> EngineOptions { get; } =
    [
        new(ResistanceTestEngineKind.Keithley2602, "RT_ProfileKeithley"),
        new(ResistanceTestEngineKind.Th2690, "RT_ProfileTh2690")
    ];
    public IReadOnlyList<ResistanceTestEditorOption<Th2690TestSpeed>> TestSpeedOptions { get; } =
    [
        new(Th2690TestSpeed.Fast, "RT_Th2690SpeedFast"),
        new(Th2690TestSpeed.Mid, "RT_Th2690SpeedMid"),
        new(Th2690TestSpeed.Slow, "RT_Th2690SpeedSlow")
    ];
    public IReadOnlyList<ResistanceTestEditorOption<Th2690ResistanceCalculationMode>> CalculationModeOptions { get; } =
    [
        new(Th2690ResistanceCalculationMode.MeasuredVoltage, "RT_Th2690CalcMeasured"),
        new(Th2690ResistanceCalculationMode.SourceVoltage, "RT_Th2690CalcSource")
    ];
    public IReadOnlyList<ResistanceTestEditorOption<Th2690GroundMode>> GroundModeOptions { get; } =
    [
        new(Th2690GroundMode.Common, "RT_Th2690GroundCommon"),
        new(Th2690GroundMode.Float, "RT_Th2690GroundFloat")
    ];
    public IReadOnlyList<ResistanceTestEditorOption<Th2690SourceOffState>> SourceOffStateOptions { get; } =
    [
        new(Th2690SourceOffState.HighImpedance, "RT_Th2690HighImpedance"),
        new(Th2690SourceOffState.Normal, "RT_Th2690Normal"),
        new(Th2690SourceOffState.Zero, "RT_Th2690Zero")
    ];
    public IReadOnlyList<ResistanceTestEditorOption<Th2690CurrentLimitResistor>> CurrentLimitResistorOptions { get; } =
    [
        new(Th2690CurrentLimitResistor.Zero, "RT_Th2690LimitZero"),
        new(Th2690CurrentLimitResistor.High20M, "RT_Th2690Limit20M")
    ];

    public ResistanceTestEngineKind SelectedEngineKind
    {
        get => _section.EngineKind;
        set
        {
            if (!_definition.SupportsEngineSelection || _section.EngineKind == value) return;
            _section.EngineKind = value;
            if (value == ResistanceTestEngineKind.Th2690)
            {
                _section.ChannelCount = 1;
                _channelCount = 1;
                ResizeChannels();
                _section.Th2690.SourceRange = _section.Th2690.SourceVoltageV <= 20 ? 1 : 2;
            }
            Raise();
            Raise(nameof(ShowKeithley));
            Raise(nameof(ShowTh2690));
            NotifyChanged();
        }
    }

    public int ChannelCount
    {
        get => _channelCount;
        set
        {
            int count = Math.Clamp(value, 1, _section.EngineKind == ResistanceTestEngineKind.Th2690 ? 1 : 16);
            if (count == _channelCount) return;
            _channelCount = count;
            _section.ChannelCount = count;
            ResizeChannels();
            Raise();
            NotifyChanged();
        }
    }
    public int TriggerTimeoutMs
    {
        get => _triggerTimeoutMs;
        set => SetSection(Math.Clamp(value, 1000, 120000), ref _triggerTimeoutMs, v => _section.TriggerTimeoutMs = v);
    }
    public double Compensation
    {
        get => _compensation;
        set => SetSection(value, ref _compensation, v => _section.Compensation = v);
    }
    public double FrequencyHz
    {
        get => _section.FrequencyHz;
        set => SetSection(Math.Clamp(value, 1, 1_000_000), v => _section.FrequencyHz = v);
    }
    public double AcVoltage
    {
        get => _section.AcVoltage;
        set => SetSection(Math.Clamp(value, 0.001, 10), v => _section.AcVoltage = v);
    }
    public string MeasurementFunction
    {
        get => _section.MeasurementFunction;
        set => SetSection(string.IsNullOrWhiteSpace(value) ? "Cp" : value.Trim(), v => _section.MeasurementFunction = v);
    }
    public string SetupCommandsText
    {
        get => string.Join(Environment.NewLine, _section.SetupCommands);
        set
        {
            string[] commands = (value ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim()).Where(c => c.Length > 0).ToArray();
            if (commands.SequenceEqual(_section.SetupCommands)) return;
            _section.SetupCommands = [.. commands];
            Raise();
            NotifyChanged();
        }
    }
    public string QueryCommand
    {
        get => _section.QueryCommand;
        set => SetSection(value?.Trim() ?? string.Empty, v => _section.QueryCommand = v);
    }
    public double TestVoltage
    {
        get => _section.TestVoltage;
        set => SetSection(5, v => _section.TestVoltage = v);
    }
    public double CurrentLimitA
    {
        get => _section.CurrentLimitA;
        set => SetSection(Math.Clamp(value, 1e-9, 1), v => _section.CurrentLimitA = v);
    }
    public double CurrentRangeA
    {
        get => _section.CurrentRangeA;
        set => SetSection(Math.Clamp(value, 1e-9, 1), v => _section.CurrentRangeA = v);
    }
    public double Nplc
    {
        get => _section.Nplc;
        set => SetSection(Math.Clamp(value, 0.001, 10), v => _section.Nplc = v);
    }
    public double SoakSeconds
    {
        get => _section.SoakSeconds;
        set => SetSection(Math.Clamp(value, 0, 3600), v => _section.SoakSeconds = v);
    }
    public double SampleOffsetSeconds
    {
        get => _section.SampleOffsetSeconds;
        set => SetSection(Math.Clamp(value, 0, 3600), v => _section.SampleOffsetSeconds = v);
    }
    public double VoltageTolerancePercent
    {
        get => _section.VoltageTolerancePercent;
        set => SetSection(Math.Clamp(value, 0.001, 100), v => _section.VoltageTolerancePercent = v);
    }
    public double MinReportableCurrentA
    {
        get => _section.MinReportableCurrentA;
        set => SetSection(Math.Clamp(value, 1e-9, 1), v => _section.MinReportableCurrentA = v);
    }
    public int SerialChannel
    {
        get => _section.SerialChannel;
        set => SetSection(Math.Clamp(value, 1, 2), v => _section.SerialChannel = v);
    }
    public double Th2690SourceVoltageV
    {
        get => _section.Th2690.SourceVoltageV;
        set
        {
            double voltage = Math.Clamp(value, 0.001, 1000);
            if (EqualityComparer<double>.Default.Equals(_section.Th2690.SourceVoltageV, voltage)) return;
            _section.Th2690.SourceVoltageV = voltage;
            _section.Th2690.SourceRange = voltage <= 20 ? 1 : 2;
            Raise();
            Raise(nameof(Th2690SourceRange));
            NotifyChanged();
        }
    }
    public int Th2690SourceRange
    {
        get => _section.Th2690.SourceRange;
        set => SetTh2690(Math.Clamp(value, 1, 2), v => _section.Th2690.SourceRange = v);
    }
    public Th2690TestSpeed Th2690TestSpeed
    {
        get => _section.Th2690.TestSpeed;
        set => SetTh2690(value, v => _section.Th2690.TestSpeed = v);
    }
    public int Th2690ResistanceRange
    {
        get => _section.Th2690.ResistanceRange;
        set => SetTh2690(Math.Clamp(value, 1, 11), v => _section.Th2690.ResistanceRange = v);
    }
    public Th2690ResistanceCalculationMode Th2690CalculationMode
    {
        get => _section.Th2690.CalculationMode;
        set => SetTh2690(value, v => _section.Th2690.CalculationMode = v);
    }
    public Th2690GroundMode Th2690GroundMode
    {
        get => _section.Th2690.GroundMode;
        set => SetTh2690(value, v => _section.Th2690.GroundMode = v);
    }
    public Th2690SourceOffState Th2690SourceOffState
    {
        get => _section.Th2690.SourceOffState;
        set => SetTh2690(value, v => _section.Th2690.SourceOffState = v);
    }
    public Th2690CurrentLimitResistor Th2690CurrentLimitResistor
    {
        get => _section.Th2690.CurrentLimitResistor;
        set => SetTh2690(value, v => _section.Th2690.CurrentLimitResistor = v);
    }
    public double Th2690TriggerDelaySeconds
    {
        get => _section.Th2690.TriggerDelaySeconds;
        set => SetTh2690(Math.Clamp(value, 0, 3600), v => _section.Th2690.TriggerDelaySeconds = v);
    }
    public double Th2690SourceStartDelaySeconds
    {
        get => _section.Th2690.SourceStartDelaySeconds;
        set => SetTh2690(Math.Clamp(value, 0, 3600), v => _section.Th2690.SourceStartDelaySeconds = v);
    }
    /// <summary>源量程为 2（0~1000V）时必须由现场确认联锁电路已接入，否则禁止加压。</summary>
    public bool Th2690InterlockConfirmed
    {
        get => _section.Th2690.InterlockConfirmed;
        set => SetTh2690(value, v => _section.Th2690.InterlockConfirmed = v);
    }

    public void Load(IModuleProfileSection? section, Action changed)
    {
        _changed = changed;
        _section = section as ResistanceTestProfileSection ?? _definition.CreateProfile();
        _section.Th2690 ??= new();
        _channelCount = _section.ChannelCount;
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _compensation = _section.Compensation;
        Channels.Clear();
        foreach (ResistanceTestChannelConfig channel in _section.Channels.OrderBy(c => c.ChannelId))
            Channels.Add(new ResistanceTestChannelRowViewModel(channel, NotifyChanged));
        Raise(nameof(Section));
        Raise(nameof(ChannelCount));
        Raise(nameof(TriggerTimeoutMs));
        Raise(nameof(Compensation));
        Raise(nameof(SelectedEngineKind));
        Raise(nameof(ShowKeithley));
        Raise(nameof(ShowTh2690));
        Raise(nameof(Th2690SourceVoltageV));
        Raise(nameof(Th2690SourceRange));
        Raise(nameof(Th2690TestSpeed));
        Raise(nameof(Th2690ResistanceRange));
        Raise(nameof(Th2690CalculationMode));
        Raise(nameof(Th2690GroundMode));
        Raise(nameof(Th2690SourceOffState));
        Raise(nameof(Th2690CurrentLimitResistor));
        Raise(nameof(Th2690TriggerDelaySeconds));
        Raise(nameof(Th2690SourceStartDelaySeconds));
        Raise(nameof(Th2690InterlockConfirmed));
    }

    private void ResizeChannels()
    {
        ResistanceTestProfileSection defaults = _definition.CreateProfile();
        while (Channels.Count < _channelCount)
        {
            int id = Channels.Count == 0 ? 1 : Channels[^1].ChannelId + 1;
            ResistanceTestChannelConfig channel = defaults.Channels.FirstOrDefault(c => c.ChannelId == id)
                ?? ResistanceTestDefinition.Channel(id, 0, 1, true);
            _section.Channels.Add(channel);
            Channels.Add(new ResistanceTestChannelRowViewModel(channel, NotifyChanged));
        }
        while (Channels.Count > _channelCount)
        {
            int id = Channels[^1].ChannelId;
            Channels.RemoveAt(Channels.Count - 1);
            _section.Channels.RemoveAll(c => c.ChannelId == id);
        }
    }

    private void SetSection<T>(T value, ref T field, Action<T> assign, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        assign(value);
        Raise(name);
        NotifyChanged();
    }
    private void SetSection<T>(T value, Action<T> assign, [CallerMemberName] string? name = null)
    {
        T current = (T)typeof(ResistanceTestProfileSection)
            .GetProperty(name ?? string.Empty)!.GetValue(_section)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        Raise(name);
        NotifyChanged();
    }
    private void SetTh2690<T>(T value, Action<T> assign, [CallerMemberName] string? name = null)
    {
        string member = name?.StartsWith("Th2690", StringComparison.Ordinal) == true ? name["Th2690".Length..] : name ?? string.Empty;
        T current = (T)typeof(Th2690ProfileSettings)
            .GetProperty(member)!.GetValue(_section.Th2690)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        Raise(name);
        NotifyChanged();
    }
    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_disposed && e.PropertyName == "item[]")
            Raise(nameof(ModuleTitle));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
    }

    private void NotifyChanged() => _changed?.Invoke();
    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record ResistanceTestEditorOption<T>(T Value, string LabelKey)
{
    public string Label => LanguageManager.Instance.TryGet(LabelKey) ?? LabelKey;
}

public sealed class ResistanceTestChannelRowViewModel(
    ResistanceTestChannelConfig model, Action changed) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public int ChannelId => model.ChannelId;
    public string Label
    {
        get => model.Label;
        set => Set(value ?? string.Empty, v => model.Label = v);
    }
    public double? LowerLimit
    {
        get => model.LowerLimit;
        set => Set(value, v => model.LowerLimit = v);
    }
    public double? UpperLimit
    {
        get => model.UpperLimit;
        set => Set(value, v => model.UpperLimit = v);
    }
    public double Compensation
    {
        get => model.Compensation;
        set => Set(value, v => model.Compensation = v);
    }
    public bool Enabled
    {
        get => model.Enabled;
        set => Set(value, v => model.Enabled = v);
    }
    private void Set<T>(T value, Action<T> assign, [CallerMemberName] string? name = null)
    {
        T current = (T)typeof(ResistanceTestChannelConfig).GetProperty(name!)!.GetValue(model)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        changed();
    }
}
