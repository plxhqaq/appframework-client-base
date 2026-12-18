using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Testing;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Services;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.Capacitance.UI.ViewModels;

public class CapacitanceProfileSectionEditorViewModel : INotifyPropertyChanged, IProfileSectionEditor, IDisposable
{
    private readonly CapacitanceDefinition _definition;
    private Action? _changed;
    private CapacitanceProfileSection _section;
    private int _triggerTimeoutMs;
    private string _displayUnit;
    private bool _disposed;

    public CapacitanceProfileSectionEditorViewModel()
    {
        _definition = CapacitanceDefinition.Instance;
        _section = _definition.CreateProfile();
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _displayUnit = CapacitanceUnits.Normalize(_section.DisplayUnit);
        MeasurementFunctionOptions = [.. Uc2836BMeasurementFunctions.Items.Select(item =>
            new CapacitanceEditorOption<string>(item.Code, item.LabelKey))];
        ManualRangeOptions = [.. Uc2836BCommands.ManualRangesOhm.Select(ohm =>
            new CapacitanceEditorOption<double>(ohm, $"{ohm.ToString("G9", CultureInfo.InvariantCulture)} Ω"))];
        ApertureOptions =
        [
            new(Uc2836BAperture.Fast, "RT_Uc2836BApertureFast"),
            new(Uc2836BAperture.Medium, "RT_Uc2836BApertureMedium"),
            new(Uc2836BAperture.Slow, "RT_Uc2836BApertureSlow")
        ];
        TriggerSourceOptions =
        [
            new(Uc2836BTriggerSource.Internal, "RT_LcrTriggerInternal"),
            new(Uc2836BTriggerSource.External, "RT_LcrTriggerExternal"),
            new(Uc2836BTriggerSource.Bus, "RT_LcrTriggerBus"),
            new(Uc2836BTriggerSource.Hold, "RT_LcrTriggerHold")
        ];
        SamplingModeOptions =
        [
            new(CapacitanceSamplingMode.ByCount, "RT_Th2690SamplingByCount"),
            new(CapacitanceSamplingMode.ByDuration, "RT_Th2690SamplingByDuration")
        ];
        AggregationOptions =
        [
            new(CapacitanceAggregationMode.Max, "RT_Th2690AggMax"),
            new(CapacitanceAggregationMode.Min, "RT_Th2690AggMin"),
            new(CapacitanceAggregationMode.Average, "RT_Th2690AggAverage"),
            new(CapacitanceAggregationMode.Median, "RT_Th2690AggMedian")
        ];
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IModuleProfileSection? Section => _section;
    public string ModuleTitle => LanguageManager.Instance[_definition.DisplayNameKey];
    public ObservableCollection<CapacitanceChannelRowViewModel> Channels { get; } = [];
    public IReadOnlyList<CapacitanceEditorOption<string>> MeasurementFunctionOptions { get; }
    public IReadOnlyList<CapacitanceEditorOption<double>> ManualRangeOptions { get; }
    public IReadOnlyList<CapacitanceEditorOption<Uc2836BAperture>> ApertureOptions { get; }
    public IReadOnlyList<CapacitanceEditorOption<Uc2836BTriggerSource>> TriggerSourceOptions { get; }
    public IReadOnlyList<CapacitanceEditorOption<CapacitanceSamplingMode>> SamplingModeOptions { get; }
    public IReadOnlyList<CapacitanceEditorOption<CapacitanceAggregationMode>> AggregationOptions { get; }
    public IReadOnlyList<string> DisplayUnits => CapacitanceUnits.Units;

    public int TriggerTimeoutMs
    {
        get => _triggerTimeoutMs;
        set => SetSection(Math.Clamp(value, 1000, 120000), ref _triggerTimeoutMs, v => _section.TriggerTimeoutMs = v);
    }
    public int NgRetryCount
    {
        get => _section.NgRetryCount;
        set => SetSection(Math.Clamp(value, 0, 10), v => _section.NgRetryCount = v);
    }
    public string DisplayUnit
    {
        get => _displayUnit;
        set
        {
            string unit = CapacitanceUnits.Normalize(value);
            if (string.Equals(_displayUnit, unit, StringComparison.Ordinal)) return;
            string from = CapacitanceUnits.Normalize(_section.DisplayUnit);
            foreach (CapacitanceChannelRowViewModel row in Channels)
                row.ConvertUnit(from, unit);
            _displayUnit = unit;
            _section.DisplayUnit = unit;
            Raise();
            NotifyChanged();
        }
    }
    public double FrequencyHz
    {
        get => _section.FrequencyHz;
        set => SetSection(Math.Clamp(value, 20, 200000), v => _section.FrequencyHz = v);
    }
    public double AcVoltage
    {
        get => _section.AcVoltage;
        set => SetSection(Math.Clamp(value, 0.005, 2), v => _section.AcVoltage = v);
    }
    public string MeasurementFunction
    {
        get => Uc2836BMeasurementFunctions.Normalize(_section.MeasurementFunction);
        set => SetSection(string.IsNullOrWhiteSpace(value) ? "CPD" : Uc2836BMeasurementFunctions.Normalize(value),
            v => _section.MeasurementFunction = v);
    }
    public bool AutoRange
    {
        get => _section.AutoRange;
        set
        {
            if (_section.AutoRange == value) return;
            _section.AutoRange = value;
            Raise();
            Raise(nameof(IsManualRangeEnabled));
            NotifyChanged();
        }
    }
    public bool IsManualRangeEnabled => !_section.AutoRange;
    public double ManualRangeOhm
    {
        get => _section.ManualRangeOhm;
        set => SetSection(value, v => _section.ManualRangeOhm = v);
    }
    public Uc2836BAperture Aperture
    {
        get => _section.Aperture;
        set => SetSection(value, v => _section.Aperture = v);
    }
    public Uc2836BTriggerSource TriggerSource
    {
        get => _section.TriggerSource;
        set => SetSection(value, v => _section.TriggerSource = v);
    }
    public CapacitanceSamplingMode SamplingMode
    {
        get => _section.SamplingMode;
        set
        {
            if (_section.SamplingMode == value) return;
            _section.SamplingMode = value;
            Raise();
            Raise(nameof(IsSamplingByCount));
            Raise(nameof(IsSamplingByDuration));
            NotifyChanged();
        }
    }
    public bool IsSamplingByCount => _section.SamplingMode == CapacitanceSamplingMode.ByCount;
    public bool IsSamplingByDuration => _section.SamplingMode == CapacitanceSamplingMode.ByDuration;
    public int SampleCount
    {
        get => _section.SampleCount;
        set => SetSection(Math.Clamp(value, 1, 10000), v => _section.SampleCount = v);
    }
    public double SamplingDurationSeconds
    {
        get => _section.SamplingDurationSeconds;
        set => SetSection(Math.Clamp(value, 1, 86400), v => _section.SamplingDurationSeconds = v);
    }
    public double SamplingIntervalSeconds
    {
        get => _section.SamplingIntervalSeconds;
        set => SetSection(Math.Clamp(value, 1, 86400), v => _section.SamplingIntervalSeconds = v);
    }
    public CapacitanceAggregationMode Aggregation
    {
        get => _section.Aggregation;
        set => SetSection(value, v => _section.Aggregation = v);
    }

    public void Load(IModuleProfileSection? section, Action changed)
    {
        _changed = changed;
        _section = section as CapacitanceProfileSection ?? _definition.CreateProfile();
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _displayUnit = CapacitanceUnits.Normalize(_section.DisplayUnit);
        CapacitanceChannelConfig[] ordered = [.. _section.Channels.OrderBy(c => c.ChannelId)];
        if (ordered.Length == 0)
        {
            _section.Channels = [CapacitanceDefinition.Channel(1, 1e-9, 1e-3, true)];
            ordered = [.. _section.Channels];
        }
        else if (ordered.Length > 1)
        {
            _section.Channels = [ordered[0]];
            ordered = [.. _section.Channels];
        }
        Channels.Clear();
        foreach (CapacitanceChannelConfig channel in ordered)
            Channels.Add(new CapacitanceChannelRowViewModel(channel, NotifyChanged));
        Raise(nameof(Section));
        Raise(nameof(TriggerTimeoutMs));
        Raise(nameof(NgRetryCount));
        Raise(nameof(DisplayUnit));
        Raise(nameof(FrequencyHz));
        Raise(nameof(AcVoltage));
        Raise(nameof(MeasurementFunction));
        Raise(nameof(AutoRange));
        Raise(nameof(IsManualRangeEnabled));
        Raise(nameof(ManualRangeOhm));
        Raise(nameof(Aperture));
        Raise(nameof(TriggerSource));
        Raise(nameof(SamplingMode));
        Raise(nameof(IsSamplingByCount));
        Raise(nameof(IsSamplingByDuration));
        Raise(nameof(SampleCount));
        Raise(nameof(SamplingDurationSeconds));
        Raise(nameof(SamplingIntervalSeconds));
        Raise(nameof(Aggregation));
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
        T current = (T)typeof(CapacitanceProfileSection)
            .GetProperty(name ?? string.Empty)!.GetValue(_section)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        Raise(name);
        NotifyChanged();
    }
    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || e.PropertyName != "item[]") return;
        Raise(nameof(ModuleTitle));
        RefreshLabels(MeasurementFunctionOptions);
        RefreshLabels(ManualRangeOptions);
        RefreshLabels(ApertureOptions);
        RefreshLabels(TriggerSourceOptions);
        RefreshLabels(SamplingModeOptions);
        RefreshLabels(AggregationOptions);
        Raise(nameof(MeasurementFunctionOptions));
        Raise(nameof(ManualRangeOptions));
        Raise(nameof(ApertureOptions));
        Raise(nameof(TriggerSourceOptions));
        Raise(nameof(SamplingModeOptions));
        Raise(nameof(AggregationOptions));
    }

    private static void RefreshLabels<T>(IEnumerable<CapacitanceEditorOption<T>> options)
    {
        foreach (CapacitanceEditorOption<T> option in options)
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

public sealed class CapacitanceEditorOption<T> : INotifyPropertyChanged
{
    public CapacitanceEditorOption(T value, string labelKey)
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

public sealed class CapacitanceChannelRowViewModel : INotifyPropertyChanged
{
    private readonly CapacitanceChannelConfig model;
    private readonly Action changed;

    public CapacitanceChannelRowViewModel(CapacitanceChannelConfig model, Action changed)
    {
        this.model = model;
        this.changed = changed;
        EditRangeCommand = ReactiveCommand.Create(() =>
        {
            string? edited = RangeEditorBridge.Edit(model.RangeText);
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
        string converted = CapacitanceUnits.ConvertRangeText(model.RangeText, fromUnit, toUnit);
        if (!string.Equals(converted, model.RangeText, StringComparison.Ordinal))
        {
            model.RangeText = converted;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeText)));
        }
        double ratio = CapacitanceUnits.FactorToBase(fromUnit) / CapacitanceUnits.FactorToBase(toUnit);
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
        T current = (T)typeof(CapacitanceChannelConfig).GetProperty(name!)!.GetValue(model)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        changed();
    }
}
