using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.UC2836B.UI.Catalogs;
using AppFramework.Hardware.Instrument.UI;

namespace AppFramework.Hardware.Instrument.UC2836B.UI.ViewModels;

/// <summary>优策 UC2836B 设备功能页（统一仪表模板：命令控制台 + 可折叠指令集目录）。</summary>
public sealed class Uc2836BConsoleViewModel : InstrumentFunctionViewModel
{
    public Uc2836BConsoleViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator coordinator)
        : base(device, instrument, coordinator, Uc2836BCommandCatalog.Build, "DWF_UC2836BModelWarning")
    {
    }
}
