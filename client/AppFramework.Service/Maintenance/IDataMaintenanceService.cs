using AppFramework.Data.Service.Base;

namespace AppFramework.Service.Maintenance
{
    /// <summary>
    /// 数据维护服务：数据库容量与目录用量统计、旧文件清理、数据库压缩（VACUUM）。
    /// 统计类方法在目标不存在时返回空值/全 0，清理类方法返回计数而不中断（占用文件跳过并计数），
    /// 供数据管理页面调用。
    /// </summary>
    public interface IDataMaintenanceService
    {
        /// <summary>测试数据文件根目录（SoftwareSettings.SaveFilePath；未配置返回 null）</summary>
        string? TestDataRootPath { get; }

        /// <summary>日志文件根目录（与日志组件默认输出目录一致）</summary>
        string LogRootPath { get; }

        /// <summary>配置根目录</summary>
        string ConfigRootPath { get; }

        /// <summary>当前是否为 SQLite 数据库（压缩按钮可见性与文件大小读取的前置条件）</summary>
        bool IsSqlite { get; }

        /// <summary>SQLite 数据库文件完整路径；非 SQLite 或未配置时返回 null</summary>
        string? DatabaseFilePath { get; }

        /// <summary>
        /// 读取数据库占用字节数（SQLite 主文件 + WAL/SHM 附加文件）。
        /// 非 SQLite 或文件不存在时返回 0。
        /// </summary>
        Task<long> GetDatabaseSizeAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 扫描目录用量：文件总数与总字节数；传入 <paramref name="before"/> 时
        /// 同时给出「最后写入时间早于该时间」的匹配统计。目录不存在时返回全 0。
        /// </summary>
        Task<DirectoryUsageInfo> ScanDirectoryAsync(string root, DateTime? before, CancellationToken cancellationToken = default);

        /// <summary>
        /// 删除目录中最后写入时间早于 <paramref name="before"/> 的文件
        /// （被占用/无权限的文件跳过并计数），随后移除空目录；根目录本身不会被删除。
        /// </summary>
        Task<DirectoryCleanResult> CleanDirectoryAsync(string root, DateTime before, CancellationToken cancellationToken = default);

        /// <summary>
        /// 「导出后清理」：将最后写入时间早于 <paramref name="before"/> 的文件复制到目标目录
        /// （保持相对目录结构），仅对复制成功的文件执行源文件删除；复制失败的文件保留并计数。
        /// 调用方须确保 <paramref name="destinationRoot"/> 不在 <paramref name="root"/> 内部。
        /// </summary>
        Task<DirectoryExportCleanResult> ExportAndCleanDirectoryAsync(string root, DateTime before, string destinationRoot, CancellationToken cancellationToken = default);

        /// <summary>
        /// 压缩数据库（仅 SQLite：WAL 检查点 + VACUUM），回收删除后的空闲页。
        /// 非 SQLite 直接返回失败提示，不抛异常。
        /// </summary>
        Task<ServiceOperateResult> CompactDatabaseAsync(CancellationToken cancellationToken = default);

        /// <summary>临时文件主目录（应用根\Temp，供临时数据页枚举全部子目录分类）。</summary>
        string TempRootPath { get; }

        /// <summary>
        /// 枚举 <see cref="TempRootPath"/> 下全部一级子目录作为临时数据分类，每项含目录名、路径、
        /// 文件数与总字节数（复用 <see cref="ScanDirectoryAsync"/> 口径）。目录不存在时返回空集合。
        /// 更新器持有的 UpdateStage / UpdateBackup 标记为 <see cref="TempCategoryInfo.IsUpdaterOwned"/>。
        /// </summary>
        Task<IReadOnlyList<TempCategoryInfo>> EnumerateTempCategoriesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 清理指定临时分类（删除其目录内全部文件，占用/无权限文件跳过并计数，保留分类根目录）。
        /// <paramref name="key"/> 为 <see cref="TempCategoryInfo.Key"/>（一级子目录名）；非法或越界 key 返回全 0 结果。
        /// </summary>
        Task<DirectoryCleanResult> CleanTempCategoryAsync(string key, CancellationToken cancellationToken = default);

        /// <summary>
        /// 清理全部“可安全清理”的临时分类（跳过更新器拥有的 <see cref="TempCategoryInfo.IsUpdaterOwned"/> 分类），
        /// 聚合删除/释放/跳过计数。由调用方（VM）在清理更新器分类前另行二次确认。
        /// </summary>
        Task<DirectoryCleanResult> CleanAllSafeTempAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>临时数据分类信息（临时数据页展示用）</summary>
    public class TempCategoryInfo
    {
        /// <summary>分类键（Temp 下一级子目录名，兼作清理定位与本地化回退显示名）</summary>
        public required string Key { get; init; }

        /// <summary>分类目录绝对路径</summary>
        public required string FullPath { get; init; }

        /// <summary>文件总数</summary>
        public int FileCount { get; set; }

        /// <summary>总字节数</summary>
        public long TotalBytes { get; set; }

        /// <summary>是否为更新器持有的分类（UpdateStage / UpdateBackup）：清理前需二次确认</summary>
        public bool IsUpdaterOwned { get; set; }
    }

    /// <summary>目录扫描结果</summary>
    public class DirectoryUsageInfo
    {
        /// <summary>文件总数</summary>
        public int FileCount { get; set; }

        /// <summary>总字节数</summary>
        public long TotalBytes { get; set; }

        /// <summary>匹配过滤条件的文件数（未传过滤条件时等于文件总数）</summary>
        public int MatchingCount { get; set; }

        /// <summary>匹配过滤条件的文件字节数（未传过滤条件时等于总字节数）</summary>
        public long MatchingBytes { get; set; }
    }

    /// <summary>目录清理结果</summary>
    public class DirectoryCleanResult
    {
        /// <summary>已删除文件数</summary>
        public int DeletedCount { get; set; }

        /// <summary>释放字节数</summary>
        public long FreedBytes { get; set; }

        /// <summary>因被占用/无权限而跳过未删除的文件数</summary>
        public int SkippedCount { get; set; }
    }

    /// <summary>目录导出清理结果</summary>
    public class DirectoryExportCleanResult
    {
        /// <summary>成功复制到备份目录的文件数</summary>
        public int ExportedCount { get; set; }

        /// <summary>成功复制的字节数</summary>
        public long ExportedBytes { get; set; }

        /// <summary>复制成功后删除的源文件数（不超过 <see cref="ExportedCount"/>）</summary>
        public int DeletedCount { get; set; }

        /// <summary>复制失败（保留未删）或删除失败的跳过文件数</summary>
        public int SkippedCount { get; set; }
    }
}
