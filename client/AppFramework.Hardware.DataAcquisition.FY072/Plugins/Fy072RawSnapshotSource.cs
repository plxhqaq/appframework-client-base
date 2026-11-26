// ============================================================================
//  文件：Fy072RawSnapshotSource.cs
//  说明：FY072 采集器原始值快照源（实现 IRawCollectorSnapshotSource）。
//        经采集器管理器按名取 Fy072UdpCollector，读其内部缓存的未换算直出帧快照。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Hardware.DataAcquisition.FY072.Plugins;

/// <summary>FY072 原始值快照源（同类型共用一个，按采集器名称过滤）。</summary>
public sealed class Fy072RawSnapshotSource : IRawCollectorSnapshotSource
{
    private readonly IDataCollectorManager _collectorManager;

    /// <param name="collectorManager">采集器管理器（按名取 FY072 采集器实例）</param>
    public Fy072RawSnapshotSource(IDataCollectorManager collectorManager)
    {
        _collectorManager = collectorManager ?? throw new ArgumentNullException(nameof(collectorManager));
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.Fy072;

    /// <inheritdoc />
    public RawChannelSnapshot? Read(string collectorName)
        => _collectorManager.GetCollector<Fy072UdpCollector>(collectorName)?.ReadRawSnapshot();
}
