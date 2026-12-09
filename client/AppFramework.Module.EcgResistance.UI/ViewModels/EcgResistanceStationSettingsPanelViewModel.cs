using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Module.EcgResistance.Models;

namespace AppFramework.Module.EcgResistance.UI.ViewModels;

public sealed class EcgResistanceStationSettingsPanelViewModel : INotifyPropertyChanged, IStationSettingsPanel
{
    private const int MaxChannelCount = 16;
    private static readonly EcgResistanceProfileSection ValidationProfile = new()
    {
        ChannelCount = MaxChannelCount,
        Channels = [.. Enumerable.Range(1, MaxChannelCount)
            .Select(id => EcgResistanceDefinition.Channel(id, 0, 1, true))]
    };
    private Action? _changed;
    private EcgResistanceStationSection _section = new();
    private bool _suppressChanged;

    public event PropertyChangedEventHandler? PropertyChanged;
    public EcgResistanceStationSection Section
    {
        get => _section;
        private set { _section = value; Raise(nameof(Section)); }
    }
    public ObservableCollection<EcgResistanceSubStationRowViewModel> SubStations { get; } = [];
    public int BarcodeLength
    {
        get => Section.BarcodeLength;
        set
        {
            int length = Math.Clamp(value, 1, 24);
            if (length == Section.BarcodeLength) return;
            Section.BarcodeLength = length;
            Raise();
            NotifyChanged();
        }
    }
    public int NgRetryCount
    {
        get => Section.NgRetryCount;
        set
        {
            int count = Math.Clamp(value, 0, 10);
            if (count == Section.NgRetryCount) return;
            Section.NgRetryCount = count;
            Raise();
            NotifyChanged();
        }
    }
    public bool TimestampFallbackWhenBarcodeEmpty
    {
        get => Section.TimestampFallbackWhenBarcodeEmpty;
        set
        {
            if (value == Section.TimestampFallbackWhenBarcodeEmpty) return;
            Section.TimestampFallbackWhenBarcodeEmpty = value;
            Raise();
            NotifyChanged();
        }
    }

    public void Load(StationHardwareConfig config, IStationHardwareBinding hardware, Action changed)
    {
        ArgumentNullException.ThrowIfNull(config);
        _changed = changed;
        _suppressChanged = true;
        try
        {
            Section = EcgResistanceStationSectionSerializer.Parse(config.ModuleSectionJson);
            SubStations.Clear();
            foreach (EcgResistanceSubStation sub in Section.SubStations)
                SubStations.Add(new EcgResistanceSubStationRowViewModel(sub, NotifyChanged));
        }
        finally { _suppressChanged = false; }
        Raise(nameof(BarcodeLength));
        Raise(nameof(NgRetryCount));
        Raise(nameof(TimestampFallbackWhenBarcodeEmpty));
    }

    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.ModuleSectionJson = EcgResistanceStationSectionSerializer.Serialize(Section);
        return target;
    }

    public IReadOnlyList<string> Validate() =>
    [
        .. EcgResistanceSectionValidator.ValidateStation(Section, ValidationProfile)
            .Select(error => string.Format(Text(error.Key), error.Member))
    ];

    public EcgResistanceSubStationRowViewModel AddSubStation()
    {
        int address = SubStations.Count == 0 ? 300
            : SubStations.Max(row => row.AddressStart) + EcgResistanceSectionValidator.PlcBlockWords;
        int firstChannel = SubStations.Count == 0 ? 1
            : Math.Clamp(SubStations.Max(row => row.LastChannel) + 1, 1, MaxChannelCount);
        EcgResistanceSubStation sub = new()
        {
            Name = CreateStationName(),
            AddressStart = Math.Clamp(address, 0, 65472),
            FirstChannel = firstChannel,
            ChannelCount = Math.Clamp(1, 1, MaxChannelCount - firstChannel + 1)
        };
        Section.SubStations.Add(sub);
        EcgResistanceSubStationRowViewModel row = new(sub, NotifyChanged);
        SubStations.Add(row);
        NotifyChanged();
        return row;
    }

    public bool RemoveSubStation(EcgResistanceSubStationRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        int index = SubStations.IndexOf(row);
        if (index < 0 || SubStations.Count <= 1) return false;
        SubStations.RemoveAt(index);
        Section.SubStations.RemoveAt(index);
        NotifyChanged();
        return true;
    }

    private string CreateStationName()
    {
        int index = 1;
        while (SubStations.Any(row => string.Equals(row.Name, $"S{index}", StringComparison.OrdinalIgnoreCase)))
            index++;
        return $"S{index}";
    }
    private void NotifyChanged()
    {
        if (!_suppressChanged) _changed?.Invoke();
    }
    private static string Text(string key) => LanguageManager.Instance.TryGet(key) ?? key;
    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class EcgResistanceSubStationRowViewModel(
    EcgResistanceSubStation model, Action changed) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public int LastChannel => FirstChannel + ChannelCount - 1;
    public string Name
    {
        get => model.Name;
        set => Set(value ?? string.Empty, v => model.Name = v);
    }
    public int AddressStart
    {
        get => model.AddressStart;
        set => Set(Math.Clamp(value, 0, 65472), v => model.AddressStart = v);
    }
    public int FirstChannel
    {
        get => model.FirstChannel;
        set
        {
            int channel = Math.Clamp(value, 1, MaxChannelCount);
            Set(channel, v => model.FirstChannel = v);
            Raise(nameof(LastChannel));
        }
    }
    public int ChannelCount
    {
        get => model.ChannelCount;
        set
        {
            int count = Math.Clamp(value, 1, MaxChannelCount);
            Set(count, v => model.ChannelCount = v);
            Raise(nameof(LastChannel));
        }
    }
    public bool Enabled
    {
        get => model.Enabled;
        set => Set(value, v => model.Enabled = v);
    }
    private void Set<T>(T value, Action<T> assign, [CallerMemberName] string? name = null)
    {
        T current = (T)typeof(EcgResistanceSubStation).GetProperty(name!)!.GetValue(model)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        Raise(name);
        changed();
    }
    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private const int MaxChannelCount = 16;
}
