using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.UI.ViewModels;

public sealed class CapacitanceStationSettingsPanelViewModel : INotifyPropertyChanged, IStationSettingsPanel
{
    private const int MaxChannelCount = 16;
    private static readonly CapacitanceProfileSection ValidationProfile = new()
    {
        ChannelCount = MaxChannelCount,
        Channels = [.. Enumerable.Range(1, MaxChannelCount)
            .Select(id => CapacitanceDefinition.Channel(id, 0, 1, true))]
    };
    private Action? _changed;
    private CapacitanceStationSection _section = new();
    private bool _suppressChanged;

    public event PropertyChangedEventHandler? PropertyChanged;
    public IStationHardwareBinding Hardware { get; private set; } = null!;
    public CapacitanceStationSection Section
    {
        get => _section;
        private set { _section = value; Raise(nameof(Section)); }
    }
    private CapacitanceSubStation Sub => EnsureSingleSubStation(Section);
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
        Hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _changed = changed;
        _suppressChanged = true;
        try
        {
            Section = CapacitanceStationSectionSerializer.Parse(config.ModuleSectionJson);
            EnsureSingleSubStation(Section);
        }
        finally { _suppressChanged = false; }
        Raise(nameof(Hardware));
        Raise(nameof(BarcodeLength));
        Raise(nameof(TimestampFallbackWhenBarcodeEmpty));
    }

    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);
        EnsureSingleSubStation(Section);
        target.ModuleSectionJson = CapacitanceStationSectionSerializer.Serialize(Section);
        return target;
    }

    public IReadOnlyList<string> Validate() =>
    [
        .. CapacitanceSectionValidator.ValidateStation(Section, ValidationProfile)
            .Select(error => string.Format(Text(error.Key), error.Member))
    ];

    private static CapacitanceSubStation EnsureSingleSubStation(CapacitanceStationSection section)
    {
        section.SubStations ??= [new()];
        if (section.SubStations.Count == 0) section.SubStations.Add(new());
        CapacitanceSubStation sub = section.SubStations.FirstOrDefault(s => s.Enabled) ?? section.SubStations[0];
        sub.Enabled = true;
        if (section.SubStations.Count != 1 || !ReferenceEquals(section.SubStations[0], sub))
        {
            section.SubStations.Clear();
            section.SubStations.Add(sub);
        }
        return sub;
    }

    private void NotifyChanged()
    {
        if (!_suppressChanged) _changed?.Invoke();
    }
    private static string Text(string key) => LanguageManager.Instance.TryGet(key) ?? key;
    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
