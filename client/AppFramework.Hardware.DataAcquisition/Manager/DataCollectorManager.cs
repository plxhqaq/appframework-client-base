
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.Manager;

namespace AppFramework.Hardware.DataAcquisition.Manager
{
    /// <summary>
    /// 数据采集器管理器：统一硬件注册表（<see cref="IHardwareRegistry"/>）之上的<b>只读类型化视图</b>（G5-2 / C1）。
    /// 不再自持实例、不再释放实例——采集器由注册表统一持有与释放；本视图仅按采集器类别投影并提供
    /// 按名/按类型查找与「启动全部/停止全部」（等同连接全部/断开全部）的批量操作。线程安全。
    /// </summary>
    public sealed class DataCollectorManager : IDataCollectorManager
    {
        private readonly IHardwareRegistry _registry;

        /// <param name="registry">统一硬件注册表（采集器实例的唯一事实源）</param>
        public DataCollectorManager(IHardwareRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        /// <summary>当前注册表内的全部采集器（按类型投影）。</summary>
        private IEnumerable<IDataCollector> CollectorDevices => _registry.Devices.OfType<IDataCollector>();

        /// <inheritdoc />
        public IReadOnlyList<IDataCollector> Collectors => [.. CollectorDevices];

        /// <inheritdoc />
        public IDataCollector? GetCollector(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return CollectorDevices.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <inheritdoc />
        public T? GetCollector<T>(string name) where T : class, IDataCollector
        {
            return GetCollector(name) as T;
        }

        /// <inheritdoc />
        public async Task StartAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (IDataCollector collector in CollectorDevices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (collector.State is HardwareConnectionState.Disconnected or HardwareConnectionState.Error)
                {
                    try
                    {
                        await collector.ConnectAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 单个失败记录在设备侧，继续下一个
                    }
                }
            }
        }

        /// <inheritdoc />
        public async Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (IDataCollector collector in CollectorDevices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (collector.State is HardwareConnectionState.Connected or HardwareConnectionState.Connecting)
                {
                    try
                    {
                        await collector.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 单个失败继续下一个
                    }
                }
            }
        }
    }
}
