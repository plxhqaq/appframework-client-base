// ============================================================================
//  文件：InternalResistanceSubStationCardViewModel.cs
//  说明：内腔电阻工位主页的结果卡片 ViewModel（每启用子站一张）。
//        - 信息行：本轮条码 + 总结果（OK 绿 / NG 红 / 未测 "--" 灰）；
//        - 通道表：档案加载后即显示通道占位，结果到来后原地替换；
//          超过 4 行时自动分两栏并排，压缩纵向高度。
//        结果由工位主页在 SubStationCompleted（状态机线程）上切回 UI 线程后写入，
//        卡片自身不做线程切换。
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Service.Persistence;
using ReactiveUI;

namespace AppFramework.Module.InternalResistance.UI.ViewModels;

/// <summary>子站结果卡片：本轮条码 + 判定 + 通道读数表。</summary>
public sealed class InternalResistanceSubStationCardViewModel(string name) : ViewModelBase
{
    private const int MaxRowsPerColumn = 4;

    /// <summary>子站名（与工位段/PLC 握手块的子站标识一致）</summary>
    public string Name { get; } = name;

    /// <summary>本轮子站条码（未测为 "--"）</summary>
    public string Barcode { get; private set; } = "--";

    /// <summary>本轮判定文本（"OK"/"NG"；未测为 "--"，视图按本值着色）</summary>
    public string OverallText { get; private set; } = "--";

    /// <summary>本轮判定（null=未测/占位，true=OK，false=NG）</summary>
    public bool? IsOk { get; private set; }

    /// <summary>当前显示单位（结果与占位都按档案显示单位展示）</summary>
    public string Unit { get; private set; } = InternalResistanceUnits.Default;

    /// <summary>通道读数行（每轮或档案切换时整体替换）</summary>
    public ObservableCollection<InternalResistanceChannelReadViewModel> Readings { get; } = [];

    /// <summary>读数表分栏（1 栏 ≤4 行，超过则均分 2 栏）</summary>
    public ObservableCollection<InternalResistanceReadingColumnViewModel> ReadingColumns { get; } = [];

    /// <summary>读数表栏数（供 UniformGrid 绑定）</summary>
    public int ReadingColumnCount => ReadingColumns.Count;

    /// <summary>写入一轮子站结果（UI 线程调用）。</summary>
    public void UpdateResult(InternalResistanceSubStationResult result, int? decimalPlaces)
    {
        ArgumentNullException.ThrowIfNull(result);

        Barcode = string.IsNullOrWhiteSpace(result.SerialNumber) ? "--" : result.SerialNumber;
        OverallText = result.IsOk ? "OK" : "NG";
        IsOk = result.IsOk;
        Unit = InternalResistanceUnits.Normalize(result.DisplayUnit);
        SetReadings(
        [
            .. result.Channels.Select(channel => new InternalResistanceChannelReadViewModel(
                channel.ChannelId,
                channel.Label,
                channel.Value,
                channel.LowerLimit,
                channel.UpperLimit,
                channel.IsOk,
                decimalPlaces))
        ], Unit);
        NotifyResult();
    }

    /// <summary>按所选档案的启用通道刷新占位行（无档案或窗口内无通道时清空数据行）。</summary>
    public void ShowPlaceholders(
        InternalResistanceProfileSection? profile, int firstChannel, int lastChannel, int? decimalPlaces)
    {
        Barcode = "--";
        OverallText = "--";
        IsOk = null;
        Unit = InternalResistanceUnits.Normalize(profile?.DisplayUnit);
        IEnumerable<InternalResistanceChannelConfig> channels = profile is null
            ? []
            : profile.Channels
                .Where(c => c.Enabled && c.ChannelId >= firstChannel && c.ChannelId <= lastChannel)
                .OrderBy(c => c.ChannelId);
        SetReadings(
        [
            .. channels.Select(channel =>
            {
                (double? lower, double? upper) = channel.GetDisplayLimits();
                return new InternalResistanceChannelReadViewModel(
                    channel.ChannelId,
                    string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
                    null,
                    lower,
                    upper,
                    null,
                    decimalPlaces);
            })
        ], Unit);
        NotifyResult();
    }

    private void SetReadings(IReadOnlyList<InternalResistanceChannelReadViewModel> rows, string unit)
    {
        Readings.Clear();
        ReadingColumns.Clear();
        foreach (InternalResistanceChannelReadViewModel row in rows)
        {
            Readings.Add(row);
        }

        int columns = rows.Count > MaxRowsPerColumn ? 2 : 1;
        int perColumn = rows.Count == 0 ? 0 : (rows.Count + columns - 1) / columns;
        for (int columnIndex = 0; columnIndex < columns; columnIndex++)
        {
            InternalResistanceReadingColumnViewModel column = new() { Unit = unit };
            foreach (InternalResistanceChannelReadViewModel row in rows.Skip(columnIndex * perColumn).Take(perColumn))
            {
                column.Rows.Add(row);
            }
            ReadingColumns.Add(column);
        }
        this.RaisePropertyChanged(nameof(ReadingColumnCount));
    }

    private void NotifyResult()
    {
        this.RaisePropertyChanged(nameof(Barcode));
        this.RaisePropertyChanged(nameof(OverallText));
        this.RaisePropertyChanged(nameof(IsOk));
        this.RaisePropertyChanged(nameof(Unit));
    }
}

public sealed class InternalResistanceReadingColumnViewModel
{
    public string Unit { get; init; } = InternalResistanceUnits.Default;

    public ObservableCollection<InternalResistanceChannelReadViewModel> Rows { get; } = [];
}

/// <summary>通道读数行（值为空显示 "--"，限值缺失显示 "-"）。</summary>
public sealed record InternalResistanceChannelReadViewModel(
    int ChannelId, string Label, double? Value, double? LowerLimit, double? UpperLimit, bool? IsOk,
    int? DecimalPlaces)
{
    /// <summary>实测值文本（Ω）</summary>
    public string ValueText => Format(Value) ?? "--";

    /// <summary>下限文本（未配置显示 "-"）</summary>
    public string LowerLimitText => Format(LowerLimit) ?? "-";

    /// <summary>上限文本（未配置显示 "-"）</summary>
    public string UpperLimitText => Format(UpperLimit) ?? "-";

    /// <summary>单项判定文本（"OK"/"NG"；占位未测显示 "--"）</summary>
    public string ResultText => IsOk is null ? "--" : IsOk.Value ? "OK" : "NG";

    /// <summary>
    /// 读数显示跟随档案「浮点数精度」：仪表原始精度为 8~9 位小数或科学计数法，
    /// 旧的固定 3 位小数会把真实读数截断。开启时先按位数 Math.Round，再输出最短往返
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
