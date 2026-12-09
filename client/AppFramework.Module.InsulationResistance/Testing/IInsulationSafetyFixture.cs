using AppFramework.Hardware.Instrument;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>真实安全硬夹具。软件不得以延时代替断开与放电。</summary>
public interface IInsulationSafetyFixture
{
    Task<bool> IsSafeAsync(CancellationToken cancellationToken = default);
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task DisconnectAndDischargeAsync(CancellationToken cancellationToken = default);
}
