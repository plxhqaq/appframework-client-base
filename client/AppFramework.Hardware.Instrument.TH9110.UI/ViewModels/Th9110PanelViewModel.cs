using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH9110.UI.Catalogs;
using AppFramework.Hardware.Instrument.UI;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.Instrument.TH9110.UI.ViewModels;

/// <summary>TH9110 设备功能页（统一仪表模板 + 仪器参数查询表与刷新）。</summary>
public sealed class Th9110PanelViewModel : InstrumentFunctionViewModel
{
    private const string Placeholder = "--";

    public Th9110PanelViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator? coordinator = null)
        : base(
            device,
            instrument,
            coordinator ?? InstrumentCommandCoordinator.Shared,
            Th9110CommandCatalog.Build)
    {
        (string LabelKey, string Command)[] queries =
        [
            ("DWF_Th9110_Param_Identity", Th9110Commands.Identity),
            ("DWF_Th9110_Param_TriggerMode", Th9110Commands.TriggerModeQuery),
            ("DWF_Th9110_Param_AutoFetch", Th9110Commands.AutoFetchQuery),
            ("DWF_Th9110_Param_DisplayPage", Th9110Commands.DisplayPageQuery),
            ("DWF_Th9110_Param_DcVoltage", Th9110Commands.DcVoltageQuery),
            ("DWF_Th9110_Param_DcCurrentUpper", Th9110Commands.DcCurrentUpperLimitQuery),
            ("DWF_Th9110_Param_DcTestTime", Th9110Commands.DcTestTimeQuery),
            ("DWF_Th9110_Param_IrVoltage", Th9110Commands.IrVoltageQuery),
            ("DWF_Th9110_Param_IrResistanceLower", Th9110Commands.IrResistanceLowerLimitQuery),
            ("DWF_Th9110_Param_IrTestTime", Th9110Commands.IrTestTimeQuery),
        ];
        foreach ((string labelKey, string command) in queries)
        {
            Rows.Add(new Th9110QueryRowViewModel(labelKey, command));
        }

        RefreshCommand = ReactiveCommand.CreateFromTask(
            RefreshAsync,
            this.WhenAnyValue(x => x.CanOperate));
    }

    public bool IsRefreshing => IsBusy;

    public ObservableCollection<Th9110QueryRowViewModel> Rows { get; } = [];

    public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource? operationCts = BeginOperation(cancellationToken);
        if (operationCts is null)
        {
            return;
        }

        try
        {
            string failedText = LanguageManager.Instance["DWF_Th9110_QueryFailed"];
            foreach (Th9110QueryRowViewModel row in Rows)
            {
                operationCts.Token.ThrowIfCancellationRequested();
                try
                {
                    string response = await Coordinator.ExecuteAsync(
                            Instrument,
                            token => Instrument.QueryAsync(row.Command, token),
                            operationCts.Token)
                        .ConfigureAwait(true);
                    row.SetValue(string.IsNullOrWhiteSpace(response) ? Placeholder : response.Trim());
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    row.SetValue(failedText);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭或取消：保留当前显示
        }
        finally
        {
            EndOperation();
        }
    }

    protected override void OnLanguageChanged()
    {
        foreach (Th9110QueryRowViewModel row in Rows)
        {
            row.RefreshLabel();
        }
    }
}

/// <summary>单条参数查询行（本地化参数名 + 查询指令 + 最近一次返回值）。</summary>
public sealed class Th9110QueryRowViewModel : ViewModelBase
{
    private readonly string _labelKey;
    private string _label;
    private string _valueText = "--";

    public Th9110QueryRowViewModel(string labelKey, string command)
    {
        _labelKey = labelKey;
        Command = command;
        _label = LanguageManager.Instance[labelKey];
    }

    /// <summary>参数名（已本地化）</summary>
    public string Label
    {
        get => _label;
        private set => this.RaiseAndSetIfChanged(ref _label, value);
    }

    /// <summary>查询指令（只读展示）</summary>
    public string Command { get; }

    /// <summary>最近一次返回值文本（未查询/失败时为占位）</summary>
    public string ValueText
    {
        get => _valueText;
        private set => this.RaiseAndSetIfChanged(ref _valueText, value);
    }

    public void SetValue(string text) => ValueText = text;

    public void RefreshLabel() => Label = LanguageManager.Instance[_labelKey];
}
