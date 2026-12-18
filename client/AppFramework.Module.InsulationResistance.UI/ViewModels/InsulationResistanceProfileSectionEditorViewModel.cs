using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Services;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.InsulationResistance.UI.ViewModels;

public class InsulationResistanceProfileSectionEditorViewModel : INotifyPropertyChanged, IProfileSectionEditor, IDisposable
{
    private readonly InsulationResistanceDefinition _definition;
    private Action? _changed;
    private InsulationResistanceProfileSection _section;
    private int _channelCount;
    private int _triggerTimeoutMs;
    private int _ngRetryCount;
    private string _displayUnit;
    private bool _disposed;

    public InsulationResistanceProfileSectionEditorViewModel()
    {
        _definition = InsulationResistanceDefinition.Instance;
        _section = _definition.CreateProfile();
        _channelCount = _section.ChannelCount;
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _ngRetryCount = _section.NgRetryCount;
        _displayUnit = InsulationResistanceUnits.Normalize(_section.DisplayUnit);
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IModuleProfileSection? Section => _section;
    public string ModuleTitle => LanguageManager.Instance[_definition.DisplayNameKey];
    public ObservableCollection<InsulationResistanceChannelRowViewModel> Channels { get; } = [];
    public IReadOnlyList<string> DisplayUnits => InsulationResistanceUnits.Units;
    public IReadOnlyList<InsulationResistanceEditorOption<int>> RangeOptions { get; } =
    [
        new(1, "RT_Th2690RangeAuto"),
        new(2, "RT_Th2690Range100T"),
        new(3, "RT_Th2690Range10T"),
        new(4, "RT_Th2690Range1T"),
        new(5, "RT_Th2690Range100G"),
        new(6, "RT_Th2690Range10G"),
        new(7, "RT_Th2690Range1G"),
        new(8, "RT_Th2690Range100M"),
        new(9, "RT_Th2690Range10M"),
        new(10, "RT_Th2690Range1M"),
        new(11, "RT_Th2690RangeManual")
    ];
    public IReadOnlyList<InsulationResistanceEditorOption<Th2690TestSpeed>> TestSpeedOptions { get; } =
    [
        new(Th2690TestSpeed.Fast, "RT_Th2690SpeedFast"),
        new(Th2690TestSpeed.Mid, "RT_Th2690SpeedMid"),
        new(Th2690TestSpeed.Slow, "RT_Th2690SpeedSlow")
    ];
    public IReadOnlyList<InsulationResistanceEditorOption<Th2690ResistanceCalculationMode>> CalculationModeOptions { get; } =
    [
        new(Th2690ResistanceCalculationMode.MeasuredVoltage, "RT_Th2690CalcMeasured"),
        new(Th2690ResistanceCalculationMode.SourceVoltage, "RT_Th2690CalcSource")
    ];
    public IReadOnlyList<InsulationResistanceEditorOption<Th2690GroundMode>> GroundModeOptions { get; } =
    [
        new(Th2690GroundMode.Common, "RT_Th2690GroundCommon"),
        new(Th2690GroundMode.Float, "RT_Th2690GroundFloat")
    ];
    public IReadOnlyList<InsulationResistanceEditorOption<Th2690SourceOffState>> SourceOffStateOptions { get; } =
    [
        new(Th2690SourceOffState.HighImpedance, "RT_Th2690HighImpedance"),
        new(Th2690SourceOffState.Normal, "RT_Th2690Normal"),
        new(Th2690SourceOffState.Zero, "RT_Th2690Zero")
    ];
    public IReadOnlyList<InsulationResistanceEditorOption<Th2690CurrentLimitResistor>> CurrentLimitResistorOptions { get; } =
    [
        new(Th2690CurrentLimitResistor.Zero, "RT_Th2690LimitZero"),
        new(Th2690CurrentLimitResistor.High20M, "RT_Th2690Limit20M")
    ];
    public IReadOnlyList<InsulationResistanceEditorOption<Th2690SamplingMode>> SamplingModeOptions { get; } =
    [
        new(Th2690SamplingMode.ByCount, "RT_Th2690SamplingByCount"),
        new(Th2690SamplingMode.ByDuration, "RT_Th2690SamplingByDuration")
    ];
    public IReadOnlyList<InsulationResistanceEditorOption<Th2690AggregationMode>> AggregationOptions { get; } =
    [
        new(Th2690AggregationMode.Max, "RT_Th2690AggMax"),
        new(Th2690AggregationMode.Min, "RT_Th2690AggMin"),
        new(Th2690AggregationMode.Average, "RT_Th2690AggAverage"),
        new(Th2690AggregationMode.Median, "RT_Th2690AggMedian")
    ];

    public int ChannelCount
    {
        get => _channelCount;
        set
        {
            const int count = 1;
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
        set => SetSection(Math.Clamp(value, 1000, 3600000), ref _triggerTimeoutMs, v => _section.TriggerTimeoutMs = v);
    }
    public int NgRetryCount
    {
        get => _ngRetryCount;
        set => SetSection(Math.Clamp(value, 0, 10), ref _ngRetryCount, v => _section.NgRetryCount = v);
    }
    public string DisplayUnit
    {
        get => _displayUnit;
        set
        {
            string unit = InsulationResistanceUnits.Normalize(value);
            if (string.Equals(_displayUnit, unit, StringComparison.Ordinal)) return;
            string from = InsulationResistanceUnits.Normalize(_section.DisplayUnit);
            foreach (InsulationResistanceChannelRowViewModel row in Channels)
                row.ConvertUnit(from, unit);
            _displayUnit = unit;
            _section.DisplayUnit = unit;
            Raise();
            NotifyChanged();
        }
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
        set
        {
            int range = Math.Clamp(value, 1, 11);
            if (_section.Th2690.ResistanceRange == range) return;
            _section.Th2690.ResistanceRange = range;
            Raise();
            Raise(nameof(IsSourceVoltageEditable));
            NotifyChanged();
        }
    }
    public bool IsSourceVoltageEditable => _section.Th2690.ResistanceRange == 11;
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
    public Th2690SamplingMode Th2690SamplingMode
    {
        get => _section.Th2690.SamplingMode;
        set
        {
            if (_section.Th2690.SamplingMode == value) return;
            _section.Th2690.SamplingMode = value;
            Raise();
            Raise(nameof(IsTh2690SamplingByCount));
            Raise(nameof(IsTh2690SamplingByDuration));
            NotifyChanged();
        }
    }
    public bool IsTh2690SamplingByCount => _section.Th2690.SamplingMode == Th2690SamplingMode.ByCount;
    public bool IsTh2690SamplingByDuration => _section.Th2690.SamplingMode == Th2690SamplingMode.ByDuration;
    public int Th2690SampleCount
    {
        get => _section.Th2690.SampleCount;
        set => SetTh2690(Math.Clamp(value, 1, 10000), v => _section.Th2690.SampleCount = v);
    }
    public double Th2690SamplingDurationSeconds
    {
        get => _section.Th2690.SamplingDurationSeconds;
        set => SetTh2690(Math.Clamp(value, 1, 86400), v => _section.Th2690.SamplingDurationSeconds = v);
    }
    public double Th2690SamplingIntervalSeconds
    {
        get => _section.Th2690.SamplingIntervalSeconds;
        set => SetTh2690(Math.Clamp(value, 1, 86400), v => _section.Th2690.SamplingIntervalSeconds = v);
    }
    public Th2690AggregationMode Th2690Aggregation
    {
        get => _section.Th2690.Aggregation;
        set => SetTh2690(value, v => _section.Th2690.Aggregation = v);
    }

    public void Load(IModuleProfileSection? section, Action changed)
    {
        _changed = changed;
        _section = section as InsulationResistanceProfileSection ?? _definition.CreateProfile();
        _section.Th2690 ??= new();
        _channelCount = _section.ChannelCount;
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _ngRetryCount = _section.NgRetryCount;
        _displayUnit = InsulationResistanceUnits.Normalize(_section.DisplayUnit);
        Channels.Clear();
        foreach (InsulationResistanceChannelConfig channel in _section.Channels.OrderBy(c => c.ChannelId))
            Channels.Add(new InsulationResistanceChannelRowViewModel(channel, NotifyChanged));
        Raise(nameof(Section));
        Raise(nameof(ChannelCount));
        Raise(nameof(TriggerTimeoutMs));
        Raise(nameof(NgRetryCount));
        Raise(nameof(DisplayUnit));
        Raise(nameof(Th2690SourceVoltageV));
        Raise(nameof(Th2690SourceRange));
        Raise(nameof(Th2690TestSpeed));
        Raise(nameof(Th2690ResistanceRange));
        Raise(nameof(IsSourceVoltageEditable));
        Raise(nameof(Th2690CalculationMode));
        Raise(nameof(Th2690GroundMode));
        Raise(nameof(Th2690SourceOffState));
        Raise(nameof(Th2690CurrentLimitResistor));
        Raise(nameof(Th2690TriggerDelaySeconds));
        Raise(nameof(Th2690SourceStartDelaySeconds));
        Raise(nameof(Th2690InterlockConfirmed));
        Raise(nameof(Th2690SamplingMode));
        Raise(nameof(IsTh2690SamplingByCount));
        Raise(nameof(IsTh2690SamplingByDuration));
        Raise(nameof(Th2690SampleCount));
        Raise(nameof(Th2690SamplingDurationSeconds));
        Raise(nameof(Th2690SamplingIntervalSeconds));
        Raise(nameof(Th2690Aggregation));
    }

    private void ResizeChannels()
    {
        InsulationResistanceProfileSection defaults = _definition.CreateProfile();
        while (Channels.Count < _channelCount)
        {
            int id = Channels.Count == 0 ? 1 : Channels[^1].ChannelId + 1;
            InsulationResistanceChannelConfig channel = defaults.Channels.FirstOrDefault(c => c.ChannelId == id)
                ?? InsulationResistanceDefinition.Channel(id, 1e6, 1e12, true);
            _section.Channels.Add(channel);
            Channels.Add(new InsulationResistanceChannelRowViewModel(channel, NotifyChanged));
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
        if (_disposed || e.PropertyName != "item[]") return;
        Raise(nameof(ModuleTitle));
        RefreshLabels(TestSpeedOptions);
        RefreshLabels(CalculationModeOptions);
        RefreshLabels(GroundModeOptions);
        RefreshLabels(SourceOffStateOptions);
        RefreshLabels(CurrentLimitResistorOptions);
        RefreshLabels(SamplingModeOptions);
        RefreshLabels(AggregationOptions);
        RefreshLabels(RangeOptions);
        Raise(nameof(TestSpeedOptions));
        Raise(nameof(CalculationModeOptions));
        Raise(nameof(GroundModeOptions));
        Raise(nameof(SourceOffStateOptions));
        Raise(nameof(CurrentLimitResistorOptions));
        Raise(nameof(SamplingModeOptions));
        Raise(nameof(AggregationOptions));
        Raise(nameof(RangeOptions));
    }

    private static void RefreshLabels<T>(IEnumerable<InsulationResistanceEditorOption<T>> options)
    {
        foreach (InsulationResistanceEditorOption<T> option in options)
            option.RefreshLabel();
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

public sealed class InsulationResistanceEditorOption<T> : INotifyPropertyChanged
{
    public InsulationResistanceEditorOption(T value, string labelKey)
    {
        Value = value;
        LabelKey = labelKey;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public T Value { get; }
    public string LabelKey { get; }
    public string Label => LanguageManager.Instance.TryGet(LabelKey) ?? LabelKey;

    internal void RefreshLabel() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
}

public sealed class InsulationResistanceChannelRowViewModel : INotifyPropertyChanged
{
    private readonly InsulationResistanceChannelConfig model;
    private readonly Action changed;

    public InsulationResistanceChannelRowViewModel(InsulationResistanceChannelConfig model, Action changed)
    {
        this.model = model;
        this.changed = changed;
        EditRangeCommand = ReactiveCommand.Create(() =>
        {
            string? edited = RangeEditorBridge.Edit(RangeText);
            if (edited is not null) RangeText = edited;
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public int ChannelId => model.ChannelId;
    public string Label
    {
        get => model.Label;
        set => Set(value ?? string.Empty, v => model.Label = v);
    }
    public string RangeText
    {
        get => model.RangeText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(model.RangeText, text, StringComparison.Ordinal)) return;
            model.RangeText = text;
            SyncLegacyLimits(text);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeText)));
            changed();
        }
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
    public double CorrectionK
    {
        get => model.CorrectionK;
        set => Set(value, v => model.CorrectionK = v);
    }
    public double CorrectionB
    {
        get => model.CorrectionB;
        set => Set(value, v => model.CorrectionB = v);
    }
    public bool Enabled
    {
        get => model.Enabled;
        set => Set(value, v => model.Enabled = v);
    }
    public ReactiveCommand<RxVoid, RxVoid> EditRangeCommand { get; }

    public void ConvertUnit(string fromUnit, string toUnit)
    {
        if (string.Equals(fromUnit, toUnit, StringComparison.Ordinal)) return;
        string converted = InsulationResistanceUnits.ConvertRangeText(model.RangeText, fromUnit, toUnit);
        if (!string.Equals(converted, model.RangeText, StringComparison.Ordinal))
        {
            model.RangeText = converted;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeText)));
        }
        double ratio = InsulationResistanceUnits.FactorToBase(fromUnit) / InsulationResistanceUnits.FactorToBase(toUnit);
        if (model.LowerLimit is { } lower && double.IsFinite(lower))
        {
            model.LowerLimit = lower * ratio;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LowerLimit)));
        }
        if (model.UpperLimit is { } upper && double.IsFinite(upper))
        {
            model.UpperLimit = upper * ratio;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpperLimit)));
        }
        changed();
    }

    private void SyncLegacyLimits(string text)
    {
        RangeCollection range = RangeCollection.Parse(text);
        if (range.IsEmpty || range.Segments.Count != 1) return;
        var segment = range.Segments[0];
        if (!double.IsFinite(segment.Low) || !double.IsFinite(segment.High)) return;
        model.LowerLimit = segment.Low;
        model.UpperLimit = segment.High;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LowerLimit)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpperLimit)));
    }

    private void Set<T>(T value, Action<T> assign, [CallerMemberName] string? name = null)
    {
        T current = (T)typeof(InsulationResistanceChannelConfig).GetProperty(name!)!.GetValue(model)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        changed();
    }
}
