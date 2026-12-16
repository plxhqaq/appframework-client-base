using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.LcrSerial.UI.Catalogs;
using AppFramework.Hardware.Instrument.UI;

namespace AppFramework.Hardware.Instrument.LcrSerial.UI.ViewModels;

/// <summary>LCR 设备功能页（统一仪表模板：命令控制台 + 可折叠指令集目录）。</summary>
public sealed class LcrSerialConsoleViewModel : InstrumentFunctionViewModel
{
    public LcrSerialConsoleViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator coordinator)
        : base(device, instrument, coordinator, LcrCommandCatalog.Build, "DWF_LcrModelWarning")
    {
    }
}
