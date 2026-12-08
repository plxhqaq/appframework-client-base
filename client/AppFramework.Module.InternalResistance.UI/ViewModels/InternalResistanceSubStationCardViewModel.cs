// ============================================================================
//  文件：InternalResistanceSubStationCardViewModel.cs
//  说明：内腔电阻工位主页的子站结果卡片 ViewModel（每启用子站一张）。
//        - 卡头：子站名 + 本轮判定（OK 绿 / NG 红 / 未测 "--" 灰）；
//        - 条码行：本轮子站条码（PLC 条码区或手动条码）；
//        - 通道表：通道号 / 名称 / 实测 / 下限 / 上限 / 单项判定。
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

/// <summary>子站结果卡片：子站名 + 本轮条码 + 判定 + 通道读数表。</summary>
public sealed class InternalResistanceSubStationCardViewModel(string name) : ViewModelBase
{
    /// <summary>子站名（与工位段/PLC 握手块的子站标识一致）</summary>
    public string Name { get; } = name;

    /// <summary>本轮子站条码（未测为 "--"）</summary>
    public string Barcode { get; private set; } = "--";

    /// <summary>本轮判定文本（"OK"/"NG"；未测为 "--"，视图按本值着色）</summary>
    public string OverallText { get; private set; } = "--";

    /// <summary>本轮判定（未测为 false；卡片头着色以 <see cref="OverallText"/> 为准）</summary>
    public bool IsOk { get; private set; }

    /// <summary>通道读数行（每轮整体替换）</summary>
    public ObservableCollection<InternalResistanceChannelReadViewModel> Readings { get; } = [];

    /// <summary>写入一轮子站结果（UI 线程调用）。</summary>
    public void UpdateResult(InternalResistanceSubStationResult result, int? decimalPlaces)
    {
        ArgumentNullException.ThrowIfNull(result);

        Barcode = string.IsNullOrWhiteSpace(result.SerialNumber) ? "--" : result.SerialNumber;
        OverallText = result.IsOk ? "OK" : "NG";
        IsOk = result.IsOk;

        Readings.Clear();
        foreach (InternalResistanceChannelReading channel in result.Channels)
        {
            Readings.Add(new(
                channel.ChannelId,
                channel.Label,
                channel.Value,
                channel.LowerLimit,
                channel.UpperLimit,
                channel.IsOk,
                decimalPlaces));
        }

        this.RaisePropertyChanged(nameof(Barcode));
        this.RaisePropertyChanged(nameof(OverallText));
        this.RaisePropertyChanged(nameof(IsOk));
    }
}

/// <summary>通道读数行（值为空显示 "--"，限值缺失显示 "-"）。</summary>
public sealed record InternalResistanceChannelReadViewModel(
    int ChannelId, string Label, double? Value, double? LowerLimit, double? UpperLimit, bool IsOk,
    int? DecimalPlaces)
{
    /// <summary>实测值文本（Ω）</summary>
    public string ValueText => Format(Value) ?? "--";

    /// <summary>下限文本（未配置显示 "-"）</summary>
    public string LowerLimitText => Format(LowerLimit) ?? "-";

    /// <summary>上限文本（未配置显示 "-"）</summary>
    public string UpperLimitText => Format(UpperLimit) ?? "-";

    /// <summary>单项判定文本（"OK"/"NG"；恒显常量，与语言设置无关）</summary>
    public string ResultText => IsOk ? "OK" : "NG";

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
