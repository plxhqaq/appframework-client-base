namespace AppFramework.Module.InternalResistance.Testing;

/// <summary>共享仪器的命令串行闸（每进程一个实例）。</summary>
public sealed class InternalResistanceInstrumentGate
{
    /// <summary>仪器命令闸：双子站共用同一台 TH2518A-30，全部命令经此串行。</summary>
    public SemaphoreSlim Semaphore { get; } = new(1, 1);
}
