// ============================================================================
//  文件：BranchComposition.cs
//  说明：版本分支裁剪的单一入口（ST-12 / architecture §11）。组合根据此决定
//        下次启动实际加载哪些测试模块与硬件插件：读取本地 VersionBranchSettings
//        的启用集合，对集中清单（TestModules.All / HardwarePlugins.*）做过滤。
//  语义：启用集合为空 = 全加载（未切换分支的机器保持既有行为，绝不因缺配置少装）；
//        非空 = 只保留集合内 Id（模块取 ModuleId，硬件取插件描述符 TypeId）。
//        过滤结果在进程内缓存一次（组合根启动期读取，运行期分支切换需重启才生效）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Extensions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Hardware.Scan.Plugins;
using AppFramework.Module;

namespace AppFramework.Composition
{
    /// <summary>
    /// 按当前版本分支裁剪后的模块/硬件清单（组合根装配入口，与 <see cref="HardwarePlugins"/>、
    /// <c>TestModules</c> 配合使用）。首次访问时读配置并计算，之后复用同一结果。
    /// </summary>
    public static class BranchComposition
    {
        private static readonly Lock _gate = new();
        private static VersionBranchSettings? _applied;

        /// <summary>当前生效的裁剪配置快照（用于展示当前分支/启用集合）。</summary>
        public static VersionBranchSettings Current => Load();

        /// <summary>分支裁剪后的测试模块清单（空启用集合 = 全量）。</summary>
        public static IReadOnlyList<ITestModuleDescriptor> Modules => Filter(TestModules.All, Load().HasModuleFilter, Load().EnabledModuleIds, m => m.ModuleId, "测试模块");

        /// <summary>分支裁剪后的采集器插件清单（空启用集合 = 全量）。</summary>
        public static IReadOnlyList<ICollectorPluginDescriptor> CollectorPlugins => Filter(HardwarePlugins.CollectorPlugins, Load().HasHardwareFilter, Load().EnabledHardwareIds, p => p.TypeId, "采集器插件");

        /// <summary>分支裁剪后的 PLC 插件清单（空启用集合 = 全量）。</summary>
        public static IReadOnlyList<IPlcPluginDescriptor> PlcPlugins => Filter(HardwarePlugins.PlcPlugins, Load().HasHardwareFilter, Load().EnabledHardwareIds, p => p.TypeId, "PLC 插件");

        /// <summary>分支裁剪后的扫码枪插件清单（空启用集合 = 全量）。</summary>
        public static IReadOnlyList<IScanPluginDescriptor> ScanPlugins => Filter(HardwarePlugins.ScanPlugins, Load().HasHardwareFilter, Load().EnabledHardwareIds, p => p.TypeId, "扫码枪插件");

        /// <summary>分支裁剪后的仪器插件清单（空启用集合 = 全量）。</summary>
        public static IReadOnlyList<IInstrumentPluginDescriptor> InstrumentPlugins => Filter(HardwarePlugins.InstrumentPlugins, Load().HasHardwareFilter, Load().EnabledHardwareIds, p => p.TypeId, "仪器插件");

        /// <summary>分支裁剪后的安卓设备插件清单（空启用集合 = 全量）。</summary>
        public static IReadOnlyList<IAndroidDevicePluginDescriptor> AndroidDevicePlugins => Filter(HardwarePlugins.AndroidDevicePlugins, Load().HasHardwareFilter, Load().EnabledHardwareIds, p => p.TypeId, "安卓设备插件");

        /// <summary>分支裁剪后的伺服压机插件清单（空启用集合 = 全量）。</summary>
        public static IReadOnlyList<IServoPressPluginDescriptor> ServoPressPlugins => Filter(HardwarePlugins.ServoPressPlugins, Load().HasHardwareFilter, Load().EnabledHardwareIds, p => p.TypeId, "伺服压机插件");

        private static VersionBranchSettings Load()
        {
            lock (_gate)
            {
                if (_applied is not null)
                {
                    return _applied;
                }

                try
                {
                    _applied = ConfigManager.Instance.Get<VersionBranchSettings>();
                }
                catch
                {
                    // 配置读失败退回默认（全加载），宁可多装也不让启动崩
                    _applied = new VersionBranchSettings();
                }

                return _applied;
            }
        }

        /// <summary>
        /// 按 Id 集合过滤清单；未启用过滤（集合空）时原样返回，避免分配与顺序漂移。
        /// 过滤后为空时回退全量并记 Error 日志（G6-12）：分支数据与服务端 Id 对不上不至于把应用装成空壳，
        /// 但须让操作人员可通过日志发现配置有误。
        /// </summary>
        private static IReadOnlyList<T> Filter<T>(IReadOnlyList<T> all, bool filterEnabled, string[] enabledIds, Func<T, string> idOf, string componentName)
        {
            if (!filterEnabled)
            {
                return all;
            }

            HashSet<string> set = new(enabledIds, StringComparer.OrdinalIgnoreCase);
            List<T> kept = [.. all.Where(item => set.Contains(idOf(item)))];
            if (kept.Count == 0)
            {
                // 编译期裁剪（如 hipot 包根本不含采集器/PLC 插件）会让 all 为空：
                // 这是分支的预期形态，不是配置错误，不应每启动都刷 Error。
                if (all.Count == 0)
                {
                    return all;
                }

                AppLogger.Error($"分支裁剪过滤后无{componentName}命中，回退全量加载；请核查分支配置 EnabledModuleIds/EnabledHardwareIds 是否与服务端注册 Id 一致", category: LogCategory.System);
                return all;
            }

            return kept;
        }
    }
}
