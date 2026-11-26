using AppFramework.Hardware.Addressing;

namespace AppFramework.Hardware.PLC.Abstractions
{
    /// <summary>
    /// 通用不可变 PLC 地址表：委托通用 <see cref="HardwareAddressProvider"/>
    /// 完成逻辑键正查 / 物理地址反查（Ordinal 字典 O(1)）与心跳读/写槽记录，之后只读。
    /// 模块侧以 <c>static Create(int stationNumber)</c> 工厂按工位偏移生成
    /// （每工位一个实例，经 <see cref="PlcAccessGuard"/> 原子快照发布）。
    /// </summary>
    public sealed class PlcAddressTable : IPlcAddressTable
    {
        private readonly HardwareAddressProvider _provider;

        /// <param name="points">地址点集合（键/物理地址重复时后声明者生效）</param>
        public PlcAddressTable(IEnumerable<HardwareAddressPoint> points)
        {
            _provider = new HardwareAddressProvider(points);
        }

        /// <inheritdoc />
        public int Count => _provider.Count;

        /// <inheritdoc />
        public IReadOnlyList<HardwareAddressPoint> Points => _provider.Points;

        /// <inheritdoc />
        public bool TryResolve(string logicalKey, out HardwareAddressPoint point)
            => _provider.TryResolve(logicalKey, out point);

        /// <inheritdoc />
        public bool TryResolveByAddress(string physicalAddress, out HardwareAddressPoint point)
            => _provider.TryResolveByAddress(physicalAddress, out point);

        /// <inheritdoc />
        public bool TryGetHeartbeatRead(out HardwareAddress address)
            => _provider.TryGetHeartbeatRead(out address);

        /// <inheritdoc />
        public bool TryGetHeartbeatWrite(out HardwareAddress address)
            => _provider.TryGetHeartbeatWrite(out address);
    }
}
