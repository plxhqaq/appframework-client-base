namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 硬件配置段的分支裁剪（与宿主 <c>BranchComposition</c> 对插件描述符的裁剪同源）：
    /// 按 <see cref="VersionBranchSettings.EnabledHardwareIds"/> 过滤采集器/PLC/扫码枪/仪器/伺服压机/安卓设备六段实例（匹配 TypeId），
    /// 让被裁掉的硬件在所有消费者视野里<b>等同不存在</b>——硬件引导不再枚举创建、硬件设置页不再展示行、
    /// 工位引用由 <c>StationConfigNormalizer</c> 回退为空（不注册 PLC 客户端）。
    ///
    /// 【为什么在聚合门面里过滤而不是各处判分支】安装器的编译期裁剪与运行期分支集合是两套口径，
    /// 若消费者各自判断，容易出现「引导看得到、设置页看不到」这类口径分裂；在 <c>ReadHardware</c> 唯一出口
    /// 过滤一次，所有读密集消费者天然一致。
    ///
    /// 【工位段原样保留】Stations 里的 CollectorName/PlcName/InstrumentName/ServoPressName/AndroidDeviceName 可能指向已裁掉的设备名，
    /// 但解析侧（<c>StationConfigNormalizer</c>）本就按「设备清单里是否还有该名」回退，空清单回退为空串，
    /// 故无需改写工位段；改写反而会在切回全量分支时丢失用户原有绑定。
    ///
    /// 语义与 <see cref="VersionBranchSettings"/> 一致：空集合 = 不裁剪（全加载，返回原对象）。
    /// </summary>
    public static class VersionBranchHardwareFilter
    {
        /// <summary>
        /// 按分支启用集合裁剪硬件聚合快照；未启用过滤时原样返回（不分配、不漂序）。
        /// </summary>
        /// <param name="hardware">聚合快照（通常是 <c>ReadHardware</c> 的新装配对象，就地改写亦安全）</param>
        /// <param name="branch">版本分支配置（null 视为未启用过滤）</param>
        public static HardwareSettings Apply(HardwareSettings hardware, VersionBranchSettings? branch)
        {
            ArgumentNullException.ThrowIfNull(hardware);
            if (branch is null || !branch.HasHardwareFilter)
            {
                return hardware;
            }

            HashSet<string> enabled = new(branch.EnabledHardwareIds, StringComparer.OrdinalIgnoreCase);
            return new HardwareSettings
            {
                StationCount = hardware.StationCount,
                Collectors = hardware.Collectors.Where(c => IsEnabled(enabled, c.TypeId)).ToList(),
                Plcs = hardware.Plcs.Where(p => IsEnabled(enabled, p.TypeId)).ToList(),
                Scanners = hardware.Scanners.Where(s => IsEnabled(enabled, s.TypeId)).ToList(),
                Instruments = hardware.Instruments.Where(i => IsEnabled(enabled, i.TypeId)).ToList(),
                ServoPresses = hardware.ServoPresses.Where(s => IsEnabled(enabled, s.TypeId)).ToList(),
                AndroidDevices = hardware.AndroidDevices.Where(a => IsEnabled(enabled, a.TypeId)).ToList(),
                Stations = hardware.Stations,
            };
        }

        /// <summary>类型标识是否在启用集合内（缺失 TypeId 的实例在裁剪分支下视为未启用）。</summary>
        private static bool IsEnabled(HashSet<string> enabled, string? typeId)
            => !string.IsNullOrWhiteSpace(typeId) && enabled.Contains(typeId);
    }
}
