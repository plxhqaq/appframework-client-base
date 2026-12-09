using System.Collections.ObjectModel;
using System.Globalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Service.Persistence;
using ReactiveUI;

namespace AppFramework.Module.InsulationResistance.UI.ViewModels;

public sealed class InsulationResistanceSubStationCardViewModel(string name) : ViewModelBase
{
    public string Name { get; } = name;
    public string Barcode { get; private set; } = "--";
    public string OverallText { get; private set; } = "--";
    public bool IsOk { get; private set; }
    public ObservableCollection<InsulationResistanceChannelReadViewModel> Readings { get; } = [];

    public void UpdateResult(InsulationResistanceRunResult result, int? decimalPlaces)
    {
        ArgumentNullException.ThrowIfNull(result);
        Barcode = string.IsNullOrWhiteSpace(result.SerialNumber) ? "--" : result.SerialNumber;
        OverallText = result.IsOk ? "OK" : "NG";
        IsOk = result.IsOk;
        Readings.Clear();
        foreach (InsulationResistanceReading channel in result.Readings)
            Readings.Add(new(channel.ChannelId, channel.Label, channel.Value,
                channel.LowerLimit, channel.UpperLimit, channel.IsOk, decimalPlaces));
        this.RaisePropertyChanged(nameof(Barcode));
        this.RaisePropertyChanged(nameof(OverallText));
        this.RaisePropertyChanged(nameof(IsOk));
    }
}

public sealed record InsulationResistanceChannelReadViewModel(
    int ChannelId, string Label, double? Value, double? LowerLimit, double? UpperLimit, bool IsOk,
    int? DecimalPlaces)
{
    public string ValueText => Format(Value) ?? "--";
    public string LowerLimitText => Format(LowerLimit) ?? "-";
    public string UpperLimitText => Format(UpperLimit) ?? "-";
    public string ResultText => IsOk ? "OK" : "NG";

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
