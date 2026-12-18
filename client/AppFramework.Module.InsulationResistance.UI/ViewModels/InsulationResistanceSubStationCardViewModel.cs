using System.Collections.ObjectModel;
using System.Globalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Service.Persistence;
using ReactiveUI;

namespace AppFramework.Module.InsulationResistance.UI.ViewModels;

public sealed class InsulationResistanceSubStationCardViewModel(string name) : ViewModelBase
{
    private const int MaxRowsPerColumn = 4;

    public string Name { get; } = name;
    public string Unit { get; private set; } = InsulationResistanceUnits.Default;
    public string Barcode { get; private set; } = "--";
    public string OverallText { get; private set; } = "--";
    public bool? IsOk { get; private set; }
    public ObservableCollection<InsulationResistanceChannelReadViewModel> Readings { get; } = [];
    public ObservableCollection<InsulationResistanceReadingColumnViewModel> ReadingColumns { get; } = [];
    public int ReadingColumnCount => ReadingColumns.Count;

    public void UpdateResult(InsulationResistanceRunResult result, int? decimalPlaces)
    {
        ArgumentNullException.ThrowIfNull(result);
        Barcode = string.IsNullOrWhiteSpace(result.SerialNumber) ? "--" : result.SerialNumber;
        OverallText = result.IsOk ? "OK" : "NG";
        IsOk = result.IsOk;
        Unit = InsulationResistanceUnits.Normalize(result.DisplayUnit);
        SetReadings(
        [
            .. result.Readings.Select(channel => new InsulationResistanceChannelReadViewModel(
                channel.ChannelId, channel.Label, channel.Value,
                channel.LowerLimit, channel.UpperLimit, channel.IsOk, decimalPlaces))
        ], Unit);
        NotifyResult();
    }

    public void ShowPlaceholders(InsulationResistanceProfileSection? profile, int firstChannel, int lastChannel, int? decimalPlaces)
    {
        Barcode = "--";
        OverallText = "--";
        IsOk = null;
        Unit = InsulationResistanceUnits.Normalize(profile?.DisplayUnit);
        IEnumerable<InsulationResistanceChannelConfig> channels = profile is null
            ? []
            : profile.Channels
                .Where(c => c.Enabled && c.ChannelId >= firstChannel && c.ChannelId <= lastChannel)
                .OrderBy(c => c.ChannelId);
        SetReadings(
        [
            .. channels.Select(channel => new InsulationResistanceChannelReadViewModel(
                channel.ChannelId,
                string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
                null,
                channel.LowerLimit,
                channel.UpperLimit,
                null,
                decimalPlaces))
        ], Unit);
        NotifyResult();
    }

    private void SetReadings(IReadOnlyList<InsulationResistanceChannelReadViewModel> rows, string unit)
    {
        Readings.Clear();
        ReadingColumns.Clear();
        foreach (InsulationResistanceChannelReadViewModel row in rows)
        {
            Readings.Add(row);
        }

        int columns = rows.Count > MaxRowsPerColumn ? 2 : 1;
        int perColumn = rows.Count == 0 ? 0 : (rows.Count + columns - 1) / columns;
        for (int columnIndex = 0; columnIndex < columns; columnIndex++)
        {
            InsulationResistanceReadingColumnViewModel column = new() { Unit = unit };
            foreach (InsulationResistanceChannelReadViewModel row in rows.Skip(columnIndex * perColumn).Take(perColumn))
            {
                column.Rows.Add(row);
            }
            ReadingColumns.Add(column);
        }
        this.RaisePropertyChanged(nameof(ReadingColumnCount));
    }

    private void NotifyResult()
    {
        this.RaisePropertyChanged(nameof(Unit));
        this.RaisePropertyChanged(nameof(Barcode));
        this.RaisePropertyChanged(nameof(OverallText));
        this.RaisePropertyChanged(nameof(IsOk));
    }
}

public sealed class InsulationResistanceReadingColumnViewModel
{
    public string Unit { get; init; } = InsulationResistanceUnits.Default;
    public ObservableCollection<InsulationResistanceChannelReadViewModel> Rows { get; } = [];
}

public sealed record InsulationResistanceChannelReadViewModel(
    int ChannelId, string Label, double? Value, double? LowerLimit, double? UpperLimit, bool? IsOk,
    int? DecimalPlaces)
{
    public string ValueText => Format(Value) ?? "--";
    public string LowerLimitText => Format(LowerLimit) ?? "-";
    public string UpperLimitText => Format(UpperLimit) ?? "-";
    public string ResultText => IsOk is null ? "--" : IsOk.Value ? "OK" : "NG";

    /// <summary>
    /// 读数显示跟随档案「浮点数精度」：仪表原始精度为 8~9 位小数或科学计数法，
    /// 固定小数位/有效位会把真实读数截断。开启时先按位数 Math.Round，再输出最短往返
    /// 文本（微小/极大值保留科学计数法，不会被固定小数位补零成 0）；关闭时输出原始精度。
    /// </summary>
    private string? Format(double? value)
    {
        if (value is not { } v)
        {
            return null;
        }

        if (!double.IsFinite(v))
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        double display = DecimalPlaces is { } places ? SavedValueRounding.Round(v, places) : v;
        return display.ToString(CultureInfo.CurrentCulture);
    }
}
