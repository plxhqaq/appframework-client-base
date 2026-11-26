using AppFramework.Core.Utils;

namespace AppFramework.Core.Config.Model
{
    /// <summary>
    /// 配置管理选项
    /// </summary>
    public class ConfigOptions
    {
        /// <summary>
        /// 配置文件根目录（自定义存储位置）。为空时使用 <see cref="DefaultBaseDirectory"/>
        /// </summary>
        public string? BaseDirectory { get; set; }

        /// <summary>
        /// 数据库文件根目录（自定义存储位置）。为空时使用 <see cref="DefaultBaseDatabaseDirectory"/>
        /// </summary>
        public string? BaseDatabaseDirectory { get; set; }

        /// <summary>
        /// 是否监视配置文件变更。开启后配置缓存在内存中，仅在文件被外部修改时才重新加载。默认 true
        /// </summary>
        public bool EnableFileWatcher { get; set; } = true;

        /// <summary>
        /// 文件变更去抖间隔（毫秒），避免一次保存触发多次重载。默认 200
        /// </summary>
        public int WatcherDebounceMilliseconds { get; set; } = 200;

        /// <summary>
        /// 序列化时是否缩进，便于人工查看和编辑配置文件。默认 true
        /// </summary>
        public bool Indented { get; set; } = true;

        /// <summary>
        /// 配置文件损坏无法反序列化时，是否先备份原文件再重置为默认值。默认 true
        /// </summary>
        public bool BackupCorruptedFile { get; set; } = true;

        // H7-C 档移除了原 public TypeNameHandling TypeNameHandling 属性（默认 None，全仓无人赋值）：
        // 它把 Newtonsoft 的类型名直接暴露到公开 API 上。配置系统已切到 System.Text.Json，
        // 磁盘上不写类型名这一行为保持不变；如需多态，请改用契约式
        // [JsonPolymorphic] + [JsonDerivedType]（见 ConfigFileStorage 类注释）。

        /// <summary>
        /// 默认配置根目录：<c>%LocalAppData%\AppFramework\{branch}\Config</c>。
        /// 按安装分支（安装器 family）隔离——不同分支的安装包共存于同一台机器时，配置互不串扰；
        /// 分支解析与目录布局见 <see cref="AppBranchIdentity"/>。
        /// </summary>
        public static string DefaultBaseDirectory => AppBranchIdentity.ConfigDirectory;

        /// <summary>
        /// 默认数据库根目录：应用根目录下 Data\Database（与 <see cref="AppFramework.Core.Utils.AppPathPlaceholder.DefaultSqliteConnectionString"/>
        /// 指向同一位置）。历史记录库不进 %LocalAppData% 是刻意为之 —— 测试记录一年能长到几十 GB，
        /// 放系统盘迟早把 C 盘写爆；放在应用旁边，装在哪块盘数据就在哪块盘。
        /// </summary>
        public static string DefaultBaseDatabaseDirectory { get; } = Path.Combine(
            AppContext.BaseDirectory,
            "Data",
            "Database");
    }
}
