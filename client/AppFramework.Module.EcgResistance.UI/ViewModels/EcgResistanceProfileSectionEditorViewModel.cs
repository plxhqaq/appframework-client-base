using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Core.Internationalization;
using AppFramework.Module.EcgResistance.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.EcgResistance.UI.ViewModels;

public class EcgResistanceProfileSectionEditorViewModel : INotifyPropertyChanged, IProfileSectionEditor, IDisposable
{
    private readonly EcgResistanceDefinition _definition;
    private Action? _changed;
    private EcgResistanceProfileSection _section;
    private int _channelCount;
    private int _triggerTimeoutMs;
    private double _compensation;
    private bool _disposed;

    public EcgResistanceProfileSectionEditorViewModel()
    {
        _definition = EcgResistanceDefinition.Instance;
        _section = _definition.CreateProfile();
        _channelCount = _section.ChannelCount;
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _compensation = _section.Compensation;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IModuleProfileSection? Section => _section;
    public string ModuleTitle => LanguageManager.Instance[_definition.DisplayNameKey];
    public ObservableCollection<EcgResistanceChannelRowViewModel> Channels { get; } = [];

    public int ChannelCount
    {
        get => _channelCount;
        set
        {
            int count = Math.Clamp(value, 1, 16);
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

    public void Load(IModuleProfileSection? section, Action changed)
    {
        _changed = changed;
        _section = section as EcgResistanceProfileSection ?? _definition.CreateProfile();
        _channelCount = _section.ChannelCount;
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _compensation = _section.Compensation;
        Channels.Clear();
        foreach (EcgResistanceChannelConfig channel in _section.Channels.OrderBy(c => c.ChannelId))
            Channels.Add(new EcgResistanceChannelRowViewModel(channel, NotifyChanged));
        Raise(nameof(Section));
        Raise(nameof(ChannelCount));
        Raise(nameof(TriggerTimeoutMs));
        Raise(nameof(Compensation));
    }

    private void ResizeChannels()
    {
        EcgResistanceProfileSection defaults = _definition.CreateProfile();
        while (Channels.Count < _channelCount)
        {
            int id = Channels.Count == 0 ? 1 : Channels[^1].ChannelId + 1;
            EcgResistanceChannelConfig channel = defaults.Channels.FirstOrDefault(c => c.ChannelId == id)
                ?? EcgResistanceDefinition.Channel(id, 0, 1, true);
            _section.Channels.Add(channel);
            Channels.Add(new EcgResistanceChannelRowViewModel(channel, NotifyChanged));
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
        T current = (T)typeof(EcgResistanceProfileSection)
            .GetProperty(name ?? string.Empty)!.GetValue(_section)!;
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

public sealed class EcgResistanceChannelRowViewModel(
    EcgResistanceChannelConfig model, Action changed) : INotifyPropertyChanged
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
        T current = (T)typeof(EcgResistanceChannelConfig).GetProperty(name!)!.GetValue(model)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        changed();
    }
}
