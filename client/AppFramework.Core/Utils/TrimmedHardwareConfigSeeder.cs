using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 裁剪分支首启的硬件配置播种（仅采集器/PLC 两段）：
    /// 出厂默认各含一个实例（FY072「采集器-1」/ ModbusTcp「ModbusTcpPlc」），若在裁剪分支（如绝缘耐压）
    /// 首启时由 ConfigManager 按默认值落盘，会留下现场不存在的幽灵硬件。本类在该两段文件尚不存在、
    /// 且分支启用集合会把默认实例裁掉时，改为播种空清单——裁剪掉的硬件从配置源头就不出现。
    ///
    /// 【位置】启动期在配置首次访问前调用：已有段文件一律尊重，不在此重写
    /// （否则用户已保存的采集器/PLC 配置会被空清单覆盖）。
    /// 读取侧仍由 <see cref="VersionBranchHardwareFilter"/> 统一过滤，本类只保证磁盘口径与运行时一致。
    /// </summary>
    public static class TrimmedHardwareConfigSeeder
    {
        private const string LogSource = "Hardware";

        /// <summary>
        /// 裁剪分支且段文件缺失时播种空清单；未启用硬件过滤（全量分支/从未裁剪）时不做任何事。
        /// 幂等：已有段文件一律跳过。
        /// </summary>
        public static void ApplyOnce(IConfigManager configManager)
        {
            ArgumentNullException.ThrowIfNull(configManager);

            // 版本分支文件不存在 = 从未裁剪：不额外造文件，也不改变既有默认播种行为。
            if (!File.Exists(configManager.GetFilePath<VersionBranchSettings>()))
            {
                return;
            }

            VersionBranchSettings branch = configManager.Get<VersionBranchSettings>();
            if (!branch.HasHardwareFilter)
            {
                return;
            }

            // 以出厂默认聚合为基准套用同一过滤器：默认实例会被裁掉 → 该段应播种空清单。
            HardwareSettings seeded = VersionBranchHardwareFilter.Apply(new HardwareSettings(), branch);

            if (seeded.Collectors.Count == 0 && !File.Exists(configManager.GetFilePath<CollectorSettings>()))
            {
                configManager.Update<CollectorSettings>(section => section.Collectors = []);
                AppLogger.Info("当前分支未启用任何采集器类型：已写入空采集器配置，不播种出厂默认实例", LogSource, category: LogCategory.Config);
            }

            if (seeded.Plcs.Count == 0 && !File.Exists(configManager.GetFilePath<PlcSettings>()))
            {
                configManager.Update<PlcSettings>(section => section.Plcs = []);
                AppLogger.Info("当前分支未启用任何 PLC 类型：已写入空 PLC 配置，不播种出厂默认实例", LogSource, category: LogCategory.Config);
            }
        }
    }
}
