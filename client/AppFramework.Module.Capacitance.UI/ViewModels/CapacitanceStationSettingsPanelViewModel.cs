using System.Collections.ObjectModel;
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
    public ObservableCollection<CapacitanceSubStationRowViewModel> SubStations { get; } = [];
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
    public string PlcHeartbeatReadAddress
    {
        get => Section.PlcHeartbeatReadAddress;
        set
        {
            string address = value ?? string.Empty;
            if (string.Equals(address, Section.PlcHeartbeatReadAddress, StringComparison.Ordinal)) return;
            Section.PlcHeartbeatReadAddress = address;
            Raise();
            NotifyChanged();
        }
    }
    public string PlcHeartbeatWriteAddress
    {
        get => Section.PlcHeartbeatWriteAddress;
        set
        {
            string address = value ?? string.Empty;
            if (string.Equals(address, Section.PlcHeartbeatWriteAddress, StringComparison.Ordinal)) return;
            Section.PlcHeartbeatWriteAddress = address;
            Raise();
            NotifyChanged();
        }
    }
    public int PlcHeartbeatPeriodMs
    {
        get => Section.PlcHeartbeatPeriodMs;
        set
        {
            int period = Math.Clamp(value, 100, 60000);
            if (period == Section.PlcHeartbeatPeriodMs) return;
            Section.PlcHeartbeatPeriodMs = period;
            Raise();
            NotifyChanged();
        }
    }
    public int PlcHeartbeatTimeoutMs
    {
        get => Section.PlcHeartbeatTimeoutMs;
        set
        {
            int timeout = Math.Clamp(value, 100, 120000);
            if (timeout == Section.PlcHeartbeatTimeoutMs) return;
            Section.PlcHeartbeatTimeoutMs = timeout;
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
            SubStations.Clear();
            foreach (CapacitanceSubStation sub in Section.SubStations)
                SubStations.Add(new CapacitanceSubStationRowViewModel(sub, NotifyChanged));
        }
        finally { _suppressChanged = false; }
        Raise(nameof(Hardware));
        Raise(nameof(BarcodeLength));
        Raise(nameof(NgRetryCount));
        Raise(nameof(TimestampFallbackWhenBarcodeEmpty));
        Raise(nameof(PlcHeartbeatReadAddress));
        Raise(nameof(PlcHeartbeatWriteAddress));
        Raise(nameof(PlcHeartbeatPeriodMs));
        Raise(nameof(PlcHeartbeatTimeoutMs));
    }

    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.ModuleSectionJson = CapacitanceStationSectionSerializer.Serialize(Section);
        return target;
    }

    public IReadOnlyList<string> Validate() =>
    [
        .. CapacitanceSectionValidator.ValidateStation(Section, ValidationProfile)
            .Select(error => string.Format(Text(error.Key), error.Member))
    ];

    public CapacitanceSubStationRowViewModel AddSubStation()
    {
        int address = SubStations.Count == 0 ? 300
            : SubStations.Max(row => row.AddressStart) + CapacitanceSectionValidator.PlcBlockWords;
        int firstChannel = SubStations.Count == 0 ? 1
            : Math.Clamp(SubStations.Max(row => row.LastChannel) + 1, 1, MaxChannelCount);
        CapacitanceSubStation sub = new()
        {
            Name = CreateStationName(),
            AddressStart = Math.Clamp(address, 0, 65472),
            FirstChannel = firstChannel,
            ChannelCount = Math.Clamp(1, 1, MaxChannelCount - firstChannel + 1)
        };
        Section.SubStations.Add(sub);
        CapacitanceSubStationRowViewModel row = new(sub, NotifyChanged);
        SubStations.Add(row);
        NotifyChanged();
        return row;
    }

    public bool RemoveSubStation(CapacitanceSubStationRowViewModel row)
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

public sealed class CapacitanceSubStationRowViewModel(
    CapacitanceSubStation model, Action changed) : INotifyPropertyChanged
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
        T current = (T)typeof(CapacitanceSubStation).GetProperty(name!)!.GetValue(model)!;
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        assign(value);
        Raise(name);
        changed();
    }
    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private const int MaxChannelCount = 16;
}
