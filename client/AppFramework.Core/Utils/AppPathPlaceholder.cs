namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 路径占位符 <see cref="AppRootToken"/>：写进配置的路径里出现它时，用「应用根目录」实时替换后再落地使用。
    /// 存在的理由只有一个 —— 配置文件里的绝对路径不可移植：换一台机器、换一次安装盘符、把应用从 C:\ 挪到 D:\，
    /// 固化的绝对路径立刻悬空（历史库打不开、数据不知道写去哪）。占位符让「装在应用旁边的数据」这一类默认值
    /// 在任意机器上都成立，同时不剥夺用户改成绝对路径的自由（改成 D:\Data 之类就按字面走）。
    /// 约定：应用根目录取 <see cref="AppContext.BaseDirectory"/>（含主程序 exe 的目录，单文件发布也能给对），
    /// 结尾带目录分隔符，故拼接时写 <c>%APPROOT%\Database</c> 而不是 <c>%APPROOT%Database</c>。
    /// </summary>
    public static class AppPathPlaceholder
    {
        /// <summary>应用根目录占位符令牌。</summary>
        public const string AppRootToken = "%APPROOT%";

        /// <summary>历史记录数据库文件名（库目录选择项只选目录，文件名统一用这个）。</summary>
        public const string DefaultDatabaseFileName = "AppDataBase.db";

        /// <summary>运行期数据主目录名（应用根\Data）。数据/日志/档案/历史统一放其下，便于人工整体管理与卸载保留。</summary>
        public const string DataRootDirectoryName = "Data";

        /// <summary>历史记录库子目录名（相对 Data 主目录）。</summary>
        public const string DefaultDatabaseDirectoryName = "Database";

        /// <summary>历史 payload 与截图子目录名（相对 Data 主目录）。</summary>
        public const string HistoryDirectoryName = "History";

        /// <summary>实时存盘导出的测试数据文件子目录名（相对 Data 主目录）。</summary>
        public const string PayloadDirectoryName = "Payload";

        /// <summary>测试档案子目录名（相对 Data 主目录）。</summary>
        public const string ProfilesDirectoryName = "Profiles";

        /// <summary>应用日志（含 Crash）子目录名（相对 Data 主目录）。</summary>
        public const string LogsDirectoryName = "Logs";

        /// <summary>运行期资源子目录名（相对 Data 主目录）：头像等用户可替换资源，卸载时随 Data 保留。</summary>
        public const string ResourcesDirectoryName = "Resources";

        /// <summary>头像子目录名（相对 Data\Resources）：上传/下载的头像文件按内容哈希命名存放。</summary>
        public const string AvatarDirectoryName = "Avatar";

        /// <summary>Python 算子脚本子目录名（相对 Data 主目录）：由安装载荷直接落位，旧版根目录在升级时搬入。</summary>
        public const string PythonScriptsDirectoryName = "PythonScripts";

        /// <summary>临时文件主目录名（应用根\Temp）：缓存/下载/备份暂存等可随时清理的内容，与 Data 持久数据分开。</summary>
        public const string TempRootDirectoryName = "Temp";

        /// <summary>默认 SQLite 连接串（含占位符，用 <see cref="Resolve"/> 展开后才是可直接连库的地址）。
        /// 令牌本身展开成结尾带分隔符的目录，所以这里直接跟在后面拼下一级目录名。</summary>
        public const string DefaultSqliteConnectionString =
            "Data Source=" + AppRootToken + DataRootDirectoryName + "\\" + DefaultDatabaseDirectoryName + "\\" + DefaultDatabaseFileName;

        /// <summary>系统库（用户/角色/登录设置）目录名，位于 %LocalAppData%\AppFramework 下，不进入应用根 Data。</summary>
        public const string SystemDirectoryName = "System";

        /// <summary>系统库文件名。</summary>
        public const string SystemDatabaseFileName = "AppSystem.db";

        /// <summary>应用根目录（结尾含目录分隔符）。</summary>
        public static string AppRootDirectory => AppContext.BaseDirectory;

        /// <summary>运行期数据主目录绝对路径（应用根\Data，目录可能尚未创建）。</summary>
        public static string DataRootDirectory =>
            Path.Combine(AppRootDirectory, DataRootDirectoryName);

        /// <summary>默认历史记录库目录的绝对路径（应用根\Data\Database）。</summary>
        public static string DefaultDatabaseDirectory =>
            Path.Combine(DataRootDirectory, DefaultDatabaseDirectoryName);

        /// <summary>默认历史记录库文件的绝对路径。</summary>
        public static string DefaultDatabaseFilePath =>
            Path.Combine(DefaultDatabaseDirectory, DefaultDatabaseFileName);

        /// <summary>默认历史 payload/截图目录（应用根\Data\History）。</summary>
        public static string DefaultHistoryDirectory =>
            Path.Combine(DataRootDirectory, HistoryDirectoryName);

        /// <summary>默认实时存盘目录（应用根\Data\Payload）。</summary>
        public static string DefaultPayloadDirectory =>
            Path.Combine(DataRootDirectory, PayloadDirectoryName);

        /// <summary>默认档案目录（应用根\Data\Profiles）。</summary>
        public static string DefaultProfilesDirectory =>
            Path.Combine(DataRootDirectory, ProfilesDirectoryName);

        /// <summary>默认日志目录（应用根\Data\Logs）。</summary>
        public static string DefaultLogsDirectory =>
            Path.Combine(DataRootDirectory, LogsDirectoryName);

        /// <summary>默认资源目录（应用根\Data\Resources）：头像等用户可替换资源。</summary>
        public static string DefaultResourcesDirectory =>
            Path.Combine(DataRootDirectory, ResourcesDirectoryName);

        /// <summary>默认头像目录（应用根\Data\Resources\Avatar）。</summary>
        public static string DefaultAvatarDirectory =>
            Path.Combine(DefaultResourcesDirectory, AvatarDirectoryName);

        /// <summary>默认 Python 算子脚本目录（应用根\Data\PythonScripts）。</summary>
        public static string DefaultPythonScriptsDirectory =>
            Path.Combine(DataRootDirectory, PythonScriptsDirectoryName);

        /// <summary>临时文件主目录（应用根\Temp，目录可能尚未创建）。</summary>
        public static string TempRootDirectory =>
            Path.Combine(AppRootDirectory, TempRootDirectoryName);

        /// <summary>系统库目录（%LocalAppData%\AppFramework\System，每 Windows 用户一套账号）。</summary>
        public static string SystemRootDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppFramework", SystemDirectoryName);

        /// <summary>系统库文件绝对路径。</summary>
        public static string SystemDatabaseFilePath =>
            Path.Combine(SystemRootDirectory, SystemDatabaseFileName);

        /// <summary>确保 Data 主目录与各持久子目录存在（启动早期调用，失败抛出由上层统一处理）。
        /// 不预建 PythonScripts：该目录由安装载荷落位，预建空目录会让「脚本缺失」回退旧路径的判断失效。</summary>
        public static void EnsureDataDirectories()
        {
            foreach (string directory in new[]
                     {
                         DefaultDatabaseDirectory,
                         DefaultHistoryDirectory,
                         DefaultPayloadDirectory,
                         DefaultProfilesDirectory,
                         DefaultLogsDirectory,
                         DefaultResourcesDirectory,
                         DefaultAvatarDirectory,
                     })
            {
                Directory.CreateDirectory(directory);
            }
        }

        /// <summary>确保临时文件主目录存在（缓存/下载/备份暂存统一落在此目录下）。</summary>
        public static void EnsureTempDirectory()
        {
            Directory.CreateDirectory(TempRootDirectory);
        }

        /// <summary>
        /// 在应用临时目录下创建一个唯一子目录（<c>{app}\Temp\{prefix}_{guid}</c>），供导出打包等一次性中间产物使用。
        /// Temp 不可写（旧安装未经过新安装器授权）时回退系统临时目录，保证功能不因目录权限回归。
        /// </summary>
        public static string CreateTempSubdirectory(string prefix)
        {
            try
            {
                string directory = Path.Combine(TempRootDirectory, $"{prefix}_{Guid.NewGuid():N}");
                Directory.CreateDirectory(directory);
                return directory;
            }
            catch (Exception)
            {
                string fallback = Path.Combine(Path.GetTempPath(), $"AppFramework_{prefix}_{Guid.NewGuid():N}");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }

        /// <summary>
        /// 展开路径（或连接串）里的占位符；入参为空原样返回。
        /// 只替换令牌本身，不校验结果合法性 —— 用户手写的怪路径由各自的解析/建目录环节去报错。
        /// 注意：<see cref="AppRootDirectory"/> 结尾已带分隔符，配置里写成 <c>%APPROOT%\Data\...</c> 时
        /// 会拼出一个重复分隔符，这里顺手收敛掉（Windows 双分隔符虽等价，但会让路径比较/日志失真）。
        /// </summary>
        public static string Resolve(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.Contains(AppRootToken, StringComparison.OrdinalIgnoreCase))
            {
                return path ?? string.Empty;
            }

            string resolved = path.Replace(AppRootToken, AppRootDirectory, StringComparison.OrdinalIgnoreCase);
            // 令牌后自带分隔符的情形：目录根已以分隔符结尾，去掉多出来的一个（只处理根后紧跟的重复，不碰 UNC 前导）
            string doubledSeparator = AppRootDirectory + Path.DirectorySeparatorChar;
            while (resolved.Contains(doubledSeparator, StringComparison.Ordinal))
            {
                resolved = resolved.Replace(doubledSeparator, AppRootDirectory, StringComparison.Ordinal);
            }
            return resolved;
        }

        /// <summary>
        /// 把绝对路径折成占位符写法：位于应用根之下时返回 <c>%APPROOT%\...</c>，否则原样返回。
        /// 用于「用户选了应用旁边的目录 / 安装器写了绝对路径 → 存盘时尽量存成可移植形式」。
        /// </summary>
        public static string TryTokenize(string? absolutePath)
        {
            if (string.IsNullOrWhiteSpace(absolutePath))
            {
                return absolutePath ?? string.Empty;
            }

            string root = Path.GetFullPath(AppRootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full;
            try
            {
                full = Path.GetFullPath(absolutePath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                // 路径含非法字符等：不折叠，按原值返回
                return absolutePath;
            }

            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return absolutePath;
            }

            return AppRootToken + full.Substring(root.Length);
        }

        /// <summary>把目录路径与库文件名拼成连接串（目录位于应用根下时自动折成占位符写法）。</summary>
        public static string BuildSqliteConnectionString(string directory, string fileName = DefaultDatabaseFileName)
        {
            string path = Path.Combine(directory, fileName);
            return "Data Source=" + TryTokenize(path);
        }

        /// <summary>
        /// 只展开连接串里 Data Source 值的占位符，其余键值与书写顺序原样保留。
        /// 与 <see cref="Resolve"/> 的区别：不把整串塞进替换器，避免连接串里别的字段意外含令牌时被改写。
        /// </summary>
        public static string ResolveConnectionString(string? connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)
                || !connectionString.Contains(AppRootToken, StringComparison.OrdinalIgnoreCase))
            {
                return connectionString ?? string.Empty;
            }

            string[] segments = connectionString.Split(';');
            for (int i = 0; i < segments.Length; i++)
            {
                int separatorIndex = segments[i].IndexOf('=');
                if (separatorIndex <= 0)
                {
                    continue;
                }

                string key = segments[i][..separatorIndex].Trim();
                if (!key.Equals("Data Source", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string value = segments[i][(separatorIndex + 1)..];
                string trimmed = value.Trim();
                string quote = trimmed.Length >= 2 && (trimmed[0] == '"' || trimmed[0] == '\'')
                    ? trimmed[..1]
                    : string.Empty;
                segments[i] = segments[i][..(separatorIndex + 1)] + quote + Resolve(trimmed.Trim('"', '\'')) + quote;
                break;
            }

            return string.Join(";", segments);
        }

        /// <summary>从连接串中取出 Data Source 的值（已展开占位符）；没有该键时返回 null。</summary>
        public static string? GetDataSource(string? connectionString)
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

                return Resolve(segment[(separatorIndex + 1)..].Trim().Trim('"', '\''));
            }

            return null;
        }
    }
}
