using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 安装程序在应用根目录留下 <see cref="DataLocationsFileName"/>（记录安装时选定的「历史记录数据库目录」与「存盘文件目录」）。
    /// 应用首次启动据此把两项写进用户配置，写一次即打标记，之后更新/重启都不再覆盖 —— 这样：
    /// · 装机时就确认好存盘路径（不必进软件设置手填）；
    /// · 「检查更新时使用已经设置的目录」由标记天然保证：安装器即便重写侧载文件，也不再推翻用户在应用里改过的选择。
    /// 值为空表示安装器未指定该项，保留应用自身默认（历史记录库默认应用根旁 Database，存盘默认沿用 SoftwareSettings 出厂值）。
    /// </summary>
    public static class InstallerDataLocations
    {
        /// <summary>应用根目录下的安装期数据位置侧载文件名（与安装器约定一致，改此名需同步安装器）。</summary>
        public const string DataLocationsFileName = "DataLocations.json";

        private const string MarkerSection = "Installer";
        private const string MarkerKey = "DataLocationsApplied";
        private const string LogSource = "Setting";

        /// <summary>侧载 JSON 结构（属性名与安装器写盘保持一致：camelCase）。</summary>
        private sealed class DataLocations
        {
            public string? HistoryDatabaseDirectory { get; set; }
            public string? SaveFilePath { get; set; }
        }

        /// <summary>
        /// 启动早期（迁移与建库之前）调用：若存在安装侧载且尚未应用过，则把选定的库目录/存盘目录写入用户配置并打标记。
        /// 全程尽力而为：侧载缺失、JSON 写坏、配置落盘异常都不抛出，绝不阻断启动。
        /// </summary>
        public static void ApplyOnce(IConfigManager configManager)
        {
            if (configManager is null)
            {
                return;
            }

            string sidecar = Path.Combine(AppPathPlaceholder.AppRootDirectory, DataLocationsFileName);
            if (!File.Exists(sidecar))
            {
                return;
            }

            try
            {
                // 已应用过一次（典型：安装后已在应用里跑过 / 更新重装）→ 尊重用户当前设置，绝不覆盖。
                if (configManager.GetValue(MarkerSection, MarkerKey) is bool applied && applied)
                {
                    return;
                }

                DataLocations? locations = JsonSerializer.Deserialize<DataLocations>(
                    File.ReadAllText(sidecar),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (locations is null)
                {
                    return;
                }

                int appliedCount = 0;
                appliedCount += ApplyDatabaseDirectory(configManager, locations.HistoryDatabaseDirectory);
                appliedCount += ApplySaveFilePath(configManager, locations.SaveFilePath);

                // 无论是否真正改到值都打标记：避免每次启动重复解析，也让后续更新明确「装机选择已消费」。
                configManager.SetValue(MarkerSection, MarkerKey, true);
                AppLogger.Info($"已应用安装期数据位置（{appliedCount} 项）：{sidecar}", LogSource, category: LogCategory.Config);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"应用安装期数据位置失败（忽略，按现有配置继续）：{ex.Message}", LogSource, category: LogCategory.Config);
            }
        }

        /// <summary>把安装选定的库目录写进 ConnectionSettings（SQLite 才生效）；返回是否改动（1/0）。</summary>
        private static int ApplyDatabaseDirectory(IConfigManager configManager, string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return 0;
            }

            ConnectionSettings conn = configManager.Get<ConnectionSettings>();
            if (conn.DatabaseType != DatabaseType.Sqlite)
            {
                return 0;
            }

            conn.DatabaseConnectionString = AppPathPlaceholder.BuildSqliteConnectionString(directory);
            configManager.Set(conn);
            return 1;
        }

        /// <summary>把安装选定的存盘目录写进 SoftwareSettings；返回是否改动（1/0）。</summary>
        private static int ApplySaveFilePath(IConfigManager configManager, string? saveFilePath)
        {
            if (string.IsNullOrWhiteSpace(saveFilePath))
            {
                return 0;
            }

            SoftwareSettings software = configManager.Get<SoftwareSettings>();
            if (string.Equals(software.SaveFilePath, saveFilePath, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            software.SaveFilePath = saveFilePath;
            configManager.Set(software);
            return 1;
        }
    }
}
