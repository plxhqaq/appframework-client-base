using AppFramework.Core.Config.Service;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 硬件配置聚合门面：把拆开的七个配置文件（CollectorSettings / PlcSettings / ScanSettings / InstrumentSettings /
    /// ServoPressSettings / AndroidDeviceSettings / StationSettings）
    /// 组合成 <see cref="HardwareSettings"/> 聚合读模型，供读密集消费者一次取全。
    ///
    /// 【为什么是扩展方法而不是注入的 IHardwareConfigFacade】全部硬件配置消费者本就持有
    /// <see cref="IConfigManager"/>（跨 Core/Orchestration/Hardware.DataAcquisition/两个 Module.UI/AppFramework 共 5 个装配、
    /// 其中 StationViewModel 还是 HomeViewModel 里手工 new 的）。给它们再塞一个门面要改 7 处构造函数与各自的
    /// 手工构造点；而本门面无状态、无缓存（缓存已由 ConfigManager 按文件持有），换成扩展方法后
    /// 「组合四段」这件事仍只写在这一处，改动面最小 —— 阶段 C 的风险预算要留给「配置文件拆分 + 迁移」本身。
    ///
    /// 【读四段而非读一个文件】拆分后各段独立落盘，一次 Read 会依次取四个文件；它们之间没有跨文件事务，
    /// 极端情况下（外部同时改文件）可能拿到跨时刻的混合快照。这与拆分前「单文件一次读」相比是新增的宽松性，
    /// 但保存侧始终以 Update&lt;段类型&gt; 整段覆写、且各段内部原子，故装配/编排消费的是稳态配置，不受影响。
    ///
    /// 【命名空间】放在 Model.Configuration（与 <see cref="HardwareConfigSnapshotBuilder"/> 同例）而非 Core.Config：
    /// 各消费者本就 using 了该命名空间，扩展方法随之可见，无需为阶段 C 再改一遍各文件的 using。
    /// </summary>
    public static class HardwareConfigFacadeExtensions
    {
        /// <summary>
        /// 读取硬件配置聚合快照（七段各取其文件，文件缺失时由 ConfigManager 建默认）。
        /// 返回的是<b>新装配</b>的对象：调用方可以就地规范化/补齐（如工位默认值回退），
        /// 但改动不会写盘、也不会影响下一次读取 —— 拆分前 Get&lt;HardwareSettings&gt;() 返回的是共享缓存实例，
        /// 就地改动会泄漏到后续读取，现已无此副作用。
        /// </summary>
        public static HardwareSettings ReadHardware(this IConfigManager configManager)
        {
            ArgumentNullException.ThrowIfNull(configManager);

            StationSettings stationSection = configManager.Get<StationSettings>();
            HardwareSettings hardware = new()
            {
                StationCount = stationSection.StationCount,
                Collectors = configManager.Get<CollectorSettings>().Collectors ?? [],
                Plcs = configManager.Get<PlcSettings>().Plcs ?? [],
                Scanners = configManager.Get<ScanSettings>().Scanners ?? [],
                Instruments = configManager.Get<InstrumentSettings>().Instruments ?? [],
                ServoPresses = configManager.Get<ServoPressSettings>().ServoPresses ?? [],
                AndroidDevices = configManager.Get<AndroidDeviceSettings>().AndroidDevices ?? [],
                Stations = stationSection.Stations ?? [],
            };

            // 安装期分支裁剪：六段设备实例按 EnabledHardwareIds 过滤（空集合 = 不裁剪）。
            // 在本唯一出口过滤，硬件引导/工位编排/设置页等所有消费者看到的集合天然一致（见 VersionBranchHardwareFilter）。
            return VersionBranchHardwareFilter.Apply(hardware, configManager.Get<VersionBranchSettings>());
        }

        /// <summary>
        /// 把七个硬件段全部恢复为默认值并落盘，返回恢复后的聚合快照。
        /// 「恢复默认」必须七段一起重置：漏一段就会留下半新半旧的硬件配置（工位引用可能指向已被重置的设备名）。
        /// </summary>
        public static HardwareSettings ResetHardware(this IConfigManager configManager)
        {
            ArgumentNullException.ThrowIfNull(configManager);

            configManager.Reset<CollectorSettings>();
            configManager.Reset<PlcSettings>();
            configManager.Reset<ScanSettings>();
            configManager.Reset<InstrumentSettings>();
            configManager.Reset<ServoPressSettings>();
            configManager.Reset<AndroidDeviceSettings>();
            configManager.Reset<StationSettings>();

            // 裁剪分支下出厂默认含一台 FY072 采集器与一台 ModbusTcp PLC：若原样落盘，
            // 被裁掉的硬件会以幽灵配置留在文件里（读取虽已过滤，但切回全量分支时会突然出现）。
            // 故恢复默认后同样按分支过滤再写回六段；工位段保留（引用由规范化器回退为空）。
            VersionBranchSettings branch = configManager.Get<VersionBranchSettings>();
            if (branch.HasHardwareFilter)
            {
                HardwareSettings defaults = VersionBranchHardwareFilter.Apply(configManager.ReadHardware(), branch);
                configManager.Update<CollectorSettings>(section => section.Collectors = defaults.Collectors);
                configManager.Update<PlcSettings>(section => section.Plcs = defaults.Plcs);
                configManager.Update<ScanSettings>(section => section.Scanners = defaults.Scanners);
                configManager.Update<InstrumentSettings>(section => section.Instruments = defaults.Instruments);
                configManager.Update<ServoPressSettings>(section => section.ServoPresses = defaults.ServoPresses);
                configManager.Update<AndroidDeviceSettings>(section => section.AndroidDevices = defaults.AndroidDevices);
            }

            return configManager.ReadHardware();
        }
    }
}
