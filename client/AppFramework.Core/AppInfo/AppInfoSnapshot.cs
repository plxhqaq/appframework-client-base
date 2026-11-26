using System.Reflection;

namespace AppFramework.Core.AppInfo
{
    /// <summary>
    /// 应用程序信息快照：版本号、发布日期、版本说明。
    ///
    /// 事实来源是 <c>appsettings.json</c> 的 <c>AppInfo</c> 节（由 App 工程读取后注入
    /// <see cref="AppInfoStore.Initialize"/>），本类只承载数据、不读配置 ——
    /// Core 不引用 <c>Microsoft.Extensions.Configuration</c>，避免为一个小节引入包依赖。
    ///
    /// 只读设计：卡片与将来的「检查更新」都要拿同一份事实做比对，运行期不允许改写。
    /// </summary>
    public sealed class AppInfoSnapshot
    {
        public AppInfoSnapshot(string version, string updateTime, string description, string productName)
        {
            Version = string.IsNullOrWhiteSpace(version) ? Unknown : version.Trim();
            UpdateTime = string.IsNullOrWhiteSpace(updateTime) ? Unknown : updateTime.Trim();
            Description = description?.Trim() ?? string.Empty;
            ProductName = string.IsNullOrWhiteSpace(productName) ? Unknown : productName.Trim();
        }

        /// <summary>占位符：配置缺失且回退也拿不到值时显示，宁可留空线索也不显示空白卡片字段</summary>
        private const string Unknown = "—";

        /// <summary>版本号，如 1.0.0</summary>
        public string Version { get; }

        /// <summary>发布日期（人工维护的字符串，格式 yyyy-MM-dd，可带 HH:mm）</summary>
        public string UpdateTime { get; }

        /// <summary>版本说明，可为空（为空时卡片不显示该行）</summary>
        public string Description { get; }

        /// <summary>产品名称，卡片标题</summary>
        public string ProductName { get; }

        /// <summary>
        /// 回退实例：appsettings 的 AppInfo 节缺失或被写坏时使用，保证卡片永远有内容。
        /// 版本取入口程序集版本（三段），更新时间取主程序 dll 的最后写入时间（近似构建日期）。
        /// </summary>
        public static AppInfoSnapshot Fallback { get; } = CreateFallback();

        private static AppInfoSnapshot CreateFallback()
        {
            Assembly? entry = Assembly.GetEntryAssembly();

            string version = entry?.GetName().Version is { } v
                ? $"{v.Major}.{v.Minor}.{v.Build}"
                : Unknown;

            string updateTime = Unknown;
            try
            {
                string? dllPath = entry?.Location;
                if (!string.IsNullOrEmpty(dllPath) && File.Exists(dllPath))
                {
                    updateTime = File.GetLastWriteTime(dllPath).ToString("yyyy-MM-dd");
                }
            }
            catch
            {
                // 取文件时间失败只影响回退值，不抛：卡片宁可显示占位符
            }

            string product = entry?.GetCustomAttribute<AssemblyProductAttribute>()?.Product
                ?? entry?.GetCustomAttribute<AssemblyTitleAttribute>()?.Title
                ?? Unknown;

            return new AppInfoSnapshot(version, updateTime, string.Empty, product);
        }
    }
}
