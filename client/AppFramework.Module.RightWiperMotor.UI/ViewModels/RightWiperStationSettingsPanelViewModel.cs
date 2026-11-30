using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.UI.ViewModels;

public sealed class RightWiperStationSettingsPanelViewModel : INotifyPropertyChanged, IStationSettingsPanel
{
    private RightWiperStationSection _section = new();
    private Action? _changed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public IStationHardwareBinding Hardware { get; private set; } = null!;

    public string AdbPath { get => _section.AdbPath; set => Set(value, _section.AdbPath, value => _section.AdbPath = value); }
    public string AdbDeviceId { get => _section.AdbDeviceId; set => Set(value, _section.AdbDeviceId, value => _section.AdbDeviceId = value); }
    public int? AdbCommandTimeoutMs { get => _section.AdbCommandTimeoutMs; set => Set(value, _section.AdbCommandTimeoutMs, value => _section.AdbCommandTimeoutMs = value); }
    public int? AdbRateLimitMs { get => _section.AdbRateLimitMs; set => Set(value, _section.AdbRateLimitMs, value => _section.AdbRateLimitMs = value); }
    public int PlcCommandTimeoutMs { get => _section.PlcCommandTimeoutMs; set => Set(value, _section.PlcCommandTimeoutMs, value => _section.PlcCommandTimeoutMs = value); }
    public int PlcReadyTimeoutMs { get => _section.PlcReadyTimeoutMs; set => Set(value, _section.PlcReadyTimeoutMs, value => _section.PlcReadyTimeoutMs = value); }

    public void Load(StationHardwareConfig config, IStationHardwareBinding hardware, Action changed)
    {
        Hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _changed = changed;
        _section = Parse(config?.ModuleSectionJson);
        Raise(nameof(Hardware));
        Raise(nameof(AdbPath));
        Raise(nameof(AdbDeviceId));
        Raise(nameof(AdbCommandTimeoutMs));
        Raise(nameof(AdbRateLimitMs));
        Raise(nameof(PlcCommandTimeoutMs));
        Raise(nameof(PlcReadyTimeoutMs));
    }

    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.ModuleSectionJson = JsonSerializer.Serialize(_section);
        return target;
    }

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (AdbCommandTimeoutMs is <= 0 || PlcCommandTimeoutMs <= 0 || PlcReadyTimeoutMs <= 0)
        {
            errors.Add(LanguageManager.Instance["RW_TimeoutPositive"]);
        }

        if (AdbRateLimitMs is < 0)
        {
            errors.Add(LanguageManager.Instance["RW_RateNonNegative"]);
        }

        return errors;
    }

    private static RightWiperStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new RightWiperStationSection();
        }

        try
        {
            return JsonSerializer.Deserialize<RightWiperStationSection>(json) ?? new RightWiperStationSection();
        }
        catch (JsonException)
        {
            return new RightWiperStationSection();
        }
    }

    private void Set<T>(T value, T current, Action<T> assign, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        assign(value);
        Raise(name);
        _changed?.Invoke();
    }

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
