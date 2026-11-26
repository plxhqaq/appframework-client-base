// ============================================================================
//  文件：ScanRoutingTable.cs
//  说明：扫码路由表（G5-5 / C2）。ScanManager 运行期路由的只读输入快照，由装配/编排层
//        从配置聚合（<see cref="HardwareSettings"/>）生成后经 <c>UpdateRouting</c> 显式推送，
//        使 ScanManager 不再直读配置层（消除其对 IConfigManager 的反向依赖）。
//        本类型为纯数据投影，映射规则与改造前 ScanManager.RefreshRouting 的两段配置循环逐字一致：
//        工位段按工位名取首个匹配（对齐旧 FirstOrDefault），扫码枪段按枪名映射取码模式与配置快照。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>单工位的扫码路由配置投影：识别码 + 绑定枪名（空串语义沿用配置：空 = 不参与 / 未绑定）。</summary>
    /// <param name="IdentifyCode">工位识别二维码</param>
    /// <param name="ScannerName">绑定的扫码枪实例名</param>
    public sealed record StationRoute(string IdentifyCode, string ScannerName);

    /// <summary>
    /// 扫码路由表：装配层读取配置后生成、显式注入 <see cref="ScanManager"/> 的只读快照。
    /// </summary>
    /// <param name="Stations">工位名 → 路由（大小写不敏感；同名取配置首个）</param>
    /// <param name="ScannerRoutingModes">枪名 → 取码模式（大小写不敏感）</param>
    /// <param name="ScannerAutoScanConfigs">枪名 → 自动扫码配置快照（大小写不敏感）</param>
    public sealed record ScanRoutingTable(
        IReadOnlyDictionary<string, StationRoute> Stations,
        IReadOnlyDictionary<string, ScanCodeRoutingMode> ScannerRoutingModes,
        IReadOnlyDictionary<string, ScanInstanceConfig> ScannerAutoScanConfigs)
    {
        /// <summary>空路由表（无工位、无枪绑定）。</summary>
        public static ScanRoutingTable Empty { get; } = new(
            new Dictionary<string, StationRoute>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, ScanCodeRoutingMode>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, ScanInstanceConfig>(StringComparer.OrdinalIgnoreCase));

        /// <summary>从配置聚合生成路由表（映射规则与改造前 RefreshRouting 内联循环逐字一致）。</summary>
        public static ScanRoutingTable From(HardwareSettings hardware)
        {
            ArgumentNullException.ThrowIfNull(hardware);

            Dictionary<string, StationRoute> stations = new(StringComparer.OrdinalIgnoreCase);
            foreach (StationHardwareConfig config in hardware.Stations)
            {
                if (string.IsNullOrWhiteSpace(config.StationName) || stations.ContainsKey(config.StationName))
                {
                    // 空名跳过；同名保留首个（对齐旧 FirstOrDefault 语义）
                    continue;
                }
                stations[config.StationName] = new StationRoute(config.StationIdentifyCode, config.ScannerName);
            }

            Dictionary<string, ScanCodeRoutingMode> modes = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ScanInstanceConfig> autoScanConfigs = new(StringComparer.OrdinalIgnoreCase);
            foreach (ScanInstanceConfig scanner in hardware.Scanners)
            {
                if (!string.IsNullOrWhiteSpace(scanner.Name))
                {
                    modes[scanner.Name] = scanner.CodeRoutingMode;
                    autoScanConfigs[scanner.Name] = scanner;
                }
            }

            return new ScanRoutingTable(stations, modes, autoScanConfigs);
        }
    }
}
