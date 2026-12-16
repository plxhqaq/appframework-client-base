namespace AppFramework.Hardware.Instrument;

/// <summary>提供仪表当前配置的指令集类型，供设备功能页展示对应指令目录。</summary>
public interface IInstrumentCommandSetProvider
{
    InstrumentCommandSet CommandSet { get; }
}
