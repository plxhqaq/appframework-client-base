using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Orchestration.Stations.Models;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 工位识别码持久化器（G5-4 拆分自 <see cref="StationOrchestrator"/> 的「工位识别码持久化」职责）。
    /// 格式与旧程序一致（<see cref="StationIdentifyCode"/>）：缺失/空白时生成并回写 StationSettings，供扫码路由与主页二维码使用。
    /// 「是否需生成」与「补齐并生成」两段判定为纯逻辑（可注入生成委托），独立出来以便单元测试钉住回退与补齐规则；
    /// 实际配置读写（<see cref="IConfigManager"/>）与异常降级仍由 <see cref="Ensure"/> 承担，语义与拆分前逐字一致。
    /// </summary>
    internal sealed class StationIdentifyCodeStore
    {
        private readonly IConfigManager _configManager;

        public StationIdentifyCodeStore(IConfigManager configManager)
            => _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));

        /// <summary>快速判定是否需要生成：前 <paramref name="stationCount"/> 个工位任一识别码缺失/空白即为 true（齐全则跳过，避免每次启动回写）。</summary>
        internal static bool NeedsGeneration(IReadOnlyList<StationHardwareConfig>? stations, int stationCount)
        {
            for (int i = 0; i < stationCount; i++)
            {
                if (stations is null || i >= stations.Count ||
                    string.IsNullOrWhiteSpace(stations[i].StationIdentifyCode))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>补齐工位列表至 <paramref name="stationCount"/>（默认项名 StationN），并为空白识别码按 <paramref name="codeFactory"/> 生成（就地修改入参列表）。</summary>
        internal static void PopulateMissing(List<StationHardwareConfig> stations, int stationCount, Func<string> codeFactory)
        {
            while (stations.Count < stationCount)
            {
                stations.Add(new StationHardwareConfig { StationName = $"Station{stations.Count + 1}" });
            }
            for (int i = 0; i < stationCount; i++)
            {
                if (string.IsNullOrWhiteSpace(stations[i].StationIdentifyCode))
                {
                    stations[i].StationIdentifyCode = codeFactory();
                }
            }
        }

        /// <summary>
        /// 确保每个工位的识别码已生成并持久化：读快照判定缺失→<see cref="IConfigManager.Update{T}"/> 补齐回写→记日志；
        /// 生成失败仅记错误、不抛出，不阻断工位装配（扫码路由退化为仅产品条码直投）。与拆分前 <c>EnsureStationIdentifyCodes</c> 等价。
        /// </summary>
        public void Ensure(HardwareSettings hardware, int stationCount)
        {
            // 快速路径：识别码齐全则跳过（避免每次启动回写配置文件）
            if (!NeedsGeneration(hardware.Stations, stationCount))
            {
                return;
            }

            try
            {
                _configManager.Update<StationSettings>(current =>
                    PopulateMissing(current.Stations, stationCount, StationIdentifyCode.Create));
                AppLogger.Info($"工位识别码已生成并保存（{stationCount} 个工位）", "Station", category: LogCategory.Config);
            }
            catch (Exception ex)
            {
                // 生成失败不阻断工位装配（扫码路由退化为仅产品条码直投）
                AppLogger.Error($"工位识别码生成失败：{ex.Message}", ex, "Station", category: LogCategory.Config);
            }
        }
    }
}
