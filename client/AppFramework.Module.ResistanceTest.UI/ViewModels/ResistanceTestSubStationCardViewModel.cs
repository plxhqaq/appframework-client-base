using System.Collections.ObjectModel;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.ResistanceTest.Models;
using ReactiveUI;

namespace AppFramework.Module.ResistanceTest.UI.ViewModels;

public sealed class ResistanceTestSubStationCardViewModel(string name) : ViewModelBase
{
    public string Name { get; } = name;
    public string Barcode { get; private set; } = "--";
    public string OverallText { get; private set; } = "--";
    public bool IsOk { get; private set; }
    public ObservableCollection<ResistanceTestChannelReadViewModel> Readings { get; } = [];

    public void UpdateResult(ResistanceTestRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Barcode = string.IsNullOrWhiteSpace(result.SerialNumber) ? "--" : result.SerialNumber;
        OverallText = result.IsOk ? "OK" : "NG";
        IsOk = result.IsOk;
        Readings.Clear();
        foreach (ResistanceTestReading channel in result.Readings)
            Readings.Add(new(channel.ChannelId, channel.Label, channel.Value,
                channel.LowerLimit, channel.UpperLimit, channel.IsOk));
        this.RaisePropertyChanged(nameof(Barcode));
        this.RaisePropertyChanged(nameof(OverallText));
        this.RaisePropertyChanged(nameof(IsOk));
    }
}

public sealed record ResistanceTestChannelReadViewModel(
    int ChannelId, string Label, double? Value, double? LowerLimit, double? UpperLimit, bool IsOk)
{
    public string ValueText => Value?.ToString("G9") ?? "--";
    public string LowerLimitText => LowerLimit?.ToString("G9") ?? "-";
    public string UpperLimitText => UpperLimit?.ToString("G9") ?? "-";
    public string ResultText => IsOk ? "OK" : "NG";
}
