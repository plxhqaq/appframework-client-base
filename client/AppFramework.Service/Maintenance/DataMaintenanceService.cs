using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Data.Abstractions;
using AppFramework.Data.Service.Base;

namespace AppFramework.Service.Maintenance
{
    /// <inheritdoc cref="IDataMaintenanceService" />
    public sealed class DataMaintenanceService : IDataMaintenanceService
    {
        /// <summary>递归枚举选项：忽略无权限目录，跳过重解析点（防符号链接成环）</summary>
        private static readonly EnumerationOptions EnumerateOptions = new()
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        private readonly IConfigManager _configManager;
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;

        public DataMaintenanceService(IConfigManager configManager, IUnitOfWorkFactory unitOfWorkFactory)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _unitOfWorkFactory = unitOfWorkFactory ?? throw new ArgumentNullException(nameof(unitOfWorkFactory));
        }

        /// <inheritdoc />
        public string? TestDataRootPath
        {
            get
            {
                string? path = _configManager.Get<SoftwareSettings>().SaveFilePath;
                // 去掉 %APPROOT% 占位符后再给「打开目录/算体积」用，否则算出来是一个不存在的相对路径
                return string.IsNullOrWhiteSpace(path) ? null : AppPathPlaceholder.Resolve(path);
            }
        }

        /// <inheritdoc />
        public string LogRootPath => new LogOptions().ResolveDirectory();

        /// <inheritdoc />
        public string ConfigRootPath => _configManager.BaseDirectory;

        /// <inheritdoc />
        public bool IsSqlite => _configManager.Get<ConnectionSettings>().DatabaseType == DatabaseType.Sqlite;

        /// <inheritdoc />
        public string? DatabaseFilePath
        {
            get
            {
                ConnectionSettings settings = _configManager.Get<ConnectionSettings>();
                return settings.DatabaseType == DatabaseType.Sqlite
                    ? ResolveSqliteDataSource(AppPathPlaceholder.ResolveConnectionString(settings.DatabaseConnectionString))
                    : null;
            }
        }

        /// <inheritdoc />
        public Task<long> GetDatabaseSizeAsync(CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                string? filePath = DatabaseFilePath;
                if (string.IsNullOrEmpty(filePath))
                {
                    return 0L;
                }

                long total = 0;
                // SQLite 主文件 + WAL/SHM 附加文件（存在才累计）
                foreach (string path in new[] { filePath, $"{filePath}-wal", $"{filePath}-shm" })
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileInfo info = new(path);
                    if (info.Exists)
                    {
                        total += info.Length;
                    }
                }
                return total;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<DirectoryUsageInfo> ScanDirectoryAsync(string root, DateTime? before, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            return Task.Run(() =>
            {
                DirectoryUsageInfo usage = new();
                if (!Directory.Exists(root))
                {
                    return usage;
                }

                foreach (string file in Directory.EnumerateFiles(root, "*", EnumerateOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileInfo info = new(file);
                    if (!info.Exists)
                    {
                        // 枚举与读取之间文件被删除，跳过
                        continue;
                    }

                    long length = info.Length;
                    usage.FileCount++;
                    usage.TotalBytes += length;
                    if (!before.HasValue || info.LastWriteTime < before.Value)
                    {
                        usage.MatchingCount++;
                        usage.MatchingBytes += length;
                    }
                }
                return usage;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<DirectoryCleanResult> CleanDirectoryAsync(string root, DateTime before, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            return Task.Run(() =>
            {
                DirectoryCleanResult result = new();
                if (!Directory.Exists(root))
                {
                    return result;
                }

                foreach (string file in Directory.EnumerateFiles(root, "*", EnumerateOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        FileInfo info = new(file);
                        if (!info.Exists || info.LastWriteTime >= before)
                        {
                            continue;
                        }

                        long length = info.Length;
                        info.Delete();
                        result.DeletedCount++;
                        result.FreedBytes += length;
                    }
                    catch (IOException)
                    {
                        // 文件被占用（例如日志正在写入）：跳过并计数，绝不强删
                        result.SkippedCount++;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // 无权限删除：跳过并计数
                        result.SkippedCount++;
                    }
                }

                RemoveEmptyDirectoriesCore(root);
                return result;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<DirectoryExportCleanResult> ExportAndCleanDirectoryAsync(string root, DateTime before, string destinationRoot, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationRoot);
            return Task.Run(() =>
            {
                DirectoryExportCleanResult result = new();
                if (!Directory.Exists(root))
                {
                    return result;
                }

                foreach (string file in Directory.EnumerateFiles(root, "*", EnumerateOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    FileInfo info = new(file);
                    if (!info.Exists || info.LastWriteTime >= before)
                    {
                        continue;
                    }

                    // 复制阶段：任一失败原因都保留源文件并计数，绝不先行删除
                    try
                    {
                        long length = info.Length;
                        string destination = Path.Combine(destinationRoot, Path.GetRelativePath(root, file));
                        string? destinationFolder = Path.GetDirectoryName(destination);
                        if (!string.IsNullOrEmpty(destinationFolder))
                        {
                            Directory.CreateDirectory(destinationFolder);
                        }

                        File.Copy(file, destination, overwrite: true);
                        result.ExportedCount++;
                        result.ExportedBytes += length;
                    }
                    catch (IOException)
                    {
                        // 文件被占用/目标磁盘空间不足/路径过长等：跳过且不删除源文件
                        result.SkippedCount++;
                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // 无权限读取源文件或写入目标目录：跳过且不删除源文件
                        result.SkippedCount++;
                        continue;
                    }
                    catch (ArgumentException)
                    {
                        // 目标路径非法：跳过且不删除源文件
                        result.SkippedCount++;
                        continue;
                    }

                    // 删除阶段：仅在复制成功后删除源文件；删除失败则保留（备份已存在）并计数
                    try
                    {
                        info.Delete();
                        result.DeletedCount++;
                    }
                    catch (IOException)
                    {
                        result.SkippedCount++;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        result.SkippedCount++;
                    }
                }

                RemoveEmptyDirectoriesCore(root);
                return result;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult> CompactDatabaseAsync(CancellationToken cancellationToken = default)
        {
            if (!IsSqlite)
            {
                return new ServiceOperateResult
                {
                    IsSuccess = false,
                    Message = LanguageManager.Instance["DM_CompactNotSqlite"]
                };
            }

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                ISqliteMaintenanceOperations maintenance = (ISqliteMaintenanceOperations)unitOfWork;
                // 先把 WAL 内容检查点回主库再 VACUUM；VACUUM 必须在无事务（autocommit）状态下执行，
                // 此处不开启事务，由数据库自提交
                await maintenance.ExecuteSqlAsync("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken).ConfigureAwait(false);
                await maintenance.ExecuteSqlAsync("VACUUM;", cancellationToken).ConfigureAwait(false);
                return new ServiceOperateResult { IsSuccess = true };
            }
            catch (Exception ex)
            {
                return new ServiceOperateResult { IsSuccess = false, Message = ex.Message, Exception = ex };
            }
        }

        /// <inheritdoc />
        public string TempRootPath => AppPathPlaceholder.TempRootDirectory;

        /// <summary>更新器持有（换文件/回滚）的分类目录名：清理前需二次确认。</summary>
        private static readonly string[] UpdaterOwnedCategoryKeys = { "UpdateStage", "UpdateBackup" };

        /// <inheritdoc />
        public Task<IReadOnlyList<TempCategoryInfo>> EnumerateTempCategoriesAsync(CancellationToken cancellationToken = default)
        {
            return Task.Run<IReadOnlyList<TempCategoryInfo>>(() =>
            {
                List<TempCategoryInfo> categories = new();
                string root = TempRootPath;
                if (!Directory.Exists(root))
                {
                    return categories;
                }

                string[] subDirectories;
                try
                {
                    subDirectories = Directory.GetDirectories(root);
                }
                catch (IOException)
                {
                    return categories;
                }
                catch (UnauthorizedAccessException)
                {
                    return categories;
                }

                foreach (string directory in subDirectories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string key = Path.GetFileName(directory);
                    if (string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    // 复用目录扫描口径（非递归根统计在 ScanDirectoryAsync 内部按递归实现）
                    DirectoryUsageInfo usage = ScanDirectoryCore(directory, before: null, cancellationToken);
                    categories.Add(new TempCategoryInfo
                    {
                        Key = key,
                        FullPath = directory,
                        FileCount = usage.FileCount,
                        TotalBytes = usage.TotalBytes,
                        IsUpdaterOwned = UpdaterOwnedCategoryKeys.Contains(key, StringComparer.OrdinalIgnoreCase),
                    });
                }

                // 按分类名稳定排序，便于页面展示
                categories.Sort((left, right) => string.CompareOrdinal(left.Key, right.Key));
                return categories;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<DirectoryCleanResult> CleanTempCategoryAsync(string key, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                DirectoryCleanResult result = new();
                if (string.IsNullOrWhiteSpace(key))
                {
                    return result;
                }

                string? directory = ResolveTempCategoryDirectory(key);
                if (directory is null || !Directory.Exists(directory))
                {
                    return result;
                }

                // 全量清理该分类内文件（DateTime.MaxValue 使 LastWriteTime 判定恒真），占用/无权限文件跳过并计数
                return CleanDirectoryCore(directory, DateTime.MaxValue, cancellationToken);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<DirectoryCleanResult> CleanAllSafeTempAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<TempCategoryInfo> categories = await EnumerateTempCategoriesAsync(cancellationToken).ConfigureAwait(false);
            DirectoryCleanResult aggregate = new();
            foreach (TempCategoryInfo category in categories)
            {
                // 跳过更新器持有的分类（由调用方在 VM 层单独二次确认后按分类清理）
                if (category.IsUpdaterOwned)
                {
                    continue;
                }

                DirectoryCleanResult single = await CleanTempCategoryAsync(category.Key, cancellationToken).ConfigureAwait(false);
                aggregate.DeletedCount += single.DeletedCount;
                aggregate.FreedBytes += single.FreedBytes;
                aggregate.SkippedCount += single.SkippedCount;
            }
            return aggregate;
        }

        /// <summary>
        /// 将分类键解析为 Temp 下的一级子目录绝对路径，并做越界校验（禁止路径遍历）。
        /// 非法键、非一级子目录或不存在时返回 null。
        /// </summary>
        private string? ResolveTempCategoryDirectory(string key)
        {
            // 拒绝含路径分隔符/根/相对跳转的键，只接受纯目录名
            if (key.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, Path.VolumeSeparatorChar }) >= 0
                || key == "." || key == ".." || Path.IsPathRooted(key))
            {
                return null;
            }

            string root = TempRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string candidate;
            string parent;
            try
            {
                candidate = Path.GetFullPath(Path.Combine(root, key));
                parent = Path.GetFullPath(Path.GetDirectoryName(candidate)!);
            }
            catch (Exception)
            {
                return null;
            }

            // 必须严格为 Temp 根下的一级子目录：父目录归一化后正好等于根
            if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return candidate;
        }

        /// <summary><see cref="ScanDirectoryAsync"/> 的同步内核，供枚举分类时避免重复起线程。</summary>
        private static DirectoryUsageInfo ScanDirectoryCore(string root, DateTime? before, CancellationToken cancellationToken)
        {
            DirectoryUsageInfo usage = new();
            if (!Directory.Exists(root))
            {
                return usage;
            }

            foreach (string file in Directory.EnumerateFiles(root, "*", EnumerateOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileInfo info = new(file);
                if (!info.Exists)
                {
                    continue;
                }

                long length = info.Length;
                usage.FileCount++;
                usage.TotalBytes += length;
                if (!before.HasValue || info.LastWriteTime < before.Value)
                {
                    usage.MatchingCount++;
                    usage.MatchingBytes += length;
                }
            }
            return usage;
        }

        /// <summary><see cref="CleanDirectoryAsync"/> 的同步内核。</summary>
        private static DirectoryCleanResult CleanDirectoryCore(string root, DateTime before, CancellationToken cancellationToken)
        {
            DirectoryCleanResult result = new();
            if (!Directory.Exists(root))
            {
                return result;
            }

            foreach (string file in Directory.EnumerateFiles(root, "*", EnumerateOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    FileInfo info = new(file);
                    if (!info.Exists || info.LastWriteTime >= before)
                    {
                        continue;
                    }

                    long length = info.Length;
                    info.Delete();
                    result.DeletedCount++;
                    result.FreedBytes += length;
                }
                catch (IOException)
                {
                    result.SkippedCount++;
                }
                catch (UnauthorizedAccessException)
                {
                    result.SkippedCount++;
                }
            }

            RemoveEmptyDirectoriesCore(root);
            return result;
        }

        /// <summary>
        /// 从连接字符串解析 SQLite 数据文件路径（分号分段匹配 "Data Source"，与 DatabaseConnectionResolver 保持一致）。
        /// 内存库、无数据源或路径非法时返回 null。
        /// </summary>
        private static string? ResolveSqliteDataSource(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                return null;
            }

            foreach (string segment in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int separatorIndex = segment.IndexOf('=');
                if (separatorIndex <= 0)
                {
                    continue;
                }
                if (!segment[..separatorIndex].Trim().Equals("Data Source", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string dataSource = segment[(separatorIndex + 1)..].Trim().Trim('"', '\'');
                if (dataSource.Length == 0 || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                try
                {
                    return Path.GetFullPath(dataSource);
                }
                catch (Exception)
                {
                    // 路径非法（含非法字符等），视为不可用
                    return null;
                }
            }
            return null;
        }

        /// <summary>自底向上移除空目录（按路径长度降序保证子目录先于父目录处理；根目录本身保留）</summary>
        private static void RemoveEmptyDirectoriesCore(string root)
        {
            try
            {
                foreach (string directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                             .OrderByDescending(path => path.Length))
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(directory).Any())
                        {
                            Directory.Delete(directory);
                        }
                    }
                    catch (IOException)
                    {
                        // 并发写入/删除导致的状态变化，忽略
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // 无权限访问，忽略
                    }
                }
            }
            catch (IOException)
            {
                // 枚举失败（目录被并发删除等），忽略
            }
            catch (UnauthorizedAccessException)
            {
                // 无权限访问，忽略
            }
        }
    }
}
