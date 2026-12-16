using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2518A30.UI.Catalogs;
using AppFramework.Hardware.Instrument.UI;

namespace AppFramework.Hardware.Instrument.TH2518A30.UI.ViewModels;

/// <summary>TH2518A-30 设备功能页（统一仪表模板：命令控制台 + 可折叠指令集目录）。</summary>
public sealed class Th2518A30ConsoleViewModel : InstrumentFunctionViewModel
{
    public Th2518A30ConsoleViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator coordinator)
        : base(device, instrument, coordinator, Th2518CommandCatalog.Build)
    {
    }
}
