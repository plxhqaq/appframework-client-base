using System.Collections.Concurrent;
using AppFramework.Core.Internationalization;
using AppFramework.Service.Profile.Models;
using AppFramework.Service.Profile.Serialization;

namespace AppFramework.Service.Profile.Manager
{
    /// <summary>
    /// 测试档案管理器实现。
    /// - 每档案一个 JSON 文件（{ProfileName}.json，System.Text.Json，缩进、省略 null、不落 CLR 类型名，见 <see cref="ProfileJson"/>）
    /// - 原子写入（先写 .tmp 再 File.Replace，避免写一半损坏档案）
    /// - 名称合法性校验（文件系统非法字符）
    /// - ConcurrentDictionary 内存缓存，保存/删除时同步刷新
    /// </summary>
    public sealed class ProfileManager : IProfileManager
    {
        private readonly ProfileOptions _options;
        private readonly IModuleProfileSectionRegistry _sectionRegistry;
        private readonly ConcurrentDictionary<string, TestProfile> _cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _ioLock = new();

        /// <summary>
        /// 创建档案管理器并加载已有档案
        /// </summary>
        /// <param name="options">档案系统选项</param>
        /// <param name="sectionRegistry">
        /// 模块档案段注册表（G6-9 · B2：经接口注入，替代对全局静态类的直接依赖）。缺省时用委托静态后端的默认实现，
        /// 与改前行为逐字一致（单一事实源）；DI 场景由 <c>AddProfileSystem</c> 注入单例。
        /// </param>
        public ProfileManager(ProfileOptions? options = null, IModuleProfileSectionRegistry? sectionRegistry = null)
        {
            _options = options ?? new ProfileOptions();
            _sectionRegistry = sectionRegistry ?? new ModuleProfileSectionRegistryService();

            // 相对路径基于应用基目录解析
            string baseDir = _options.BaseDirectory;
            ProfilesDirectory = Path.IsPathRooted(baseDir)
                ? baseDir
                : Path.Combine(AppContext.BaseDirectory, baseDir);

            LoadAll();
        }

        /// <inheritdoc />
        public event EventHandler? ProfilesChanged;

        private void OnProfilesChanged()
        {
            // 在 IO 锁外调用（订阅者回调内可安全访问 GetAllProfileNames 等无锁方法）。
            // 逐个调用订阅者并隔离异常：单个订阅者（如某工位刷新）失败不影响其他订阅者
            EventHandler? handlers = ProfilesChanged;
            if (handlers is null)
            {
                return;
            }

            foreach (Delegate subscriber in handlers.GetInvocationList())
            {
                try
                {
                    ((EventHandler)subscriber)(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(string.Format(LanguageManager.Instance["LOG_ProfilesSubEx"], ex.Message));
                }
            }
        }

        /// <inheritdoc />
        public string ProfilesDirectory { get; }

        /// <inheritdoc />
        public IReadOnlyList<string> GetAllProfileNames()
        {
            return [.. _cache.Keys];
        }

        /// <inheritdoc />
        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId)
        {
            return [.. GetProfilesByModule(moduleId).Select(p => p.ProfileName)];
        }

        /// <inheritdoc />
        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId)
        {
            if (string.IsNullOrWhiteSpace(moduleId))
            {
                return [.. _cache.Values];
            }

            // 遗留空 ModuleId 档案（改造前存量）对所有模块可见，重新保存后归类
            return [.. _cache.Values.Where(p =>
                string.IsNullOrEmpty(p.ModuleId) ||
                string.Equals(p.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase))];
        }

        /// <inheritdoc />
        public TestProfile? GetProfile(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return _cache.TryGetValue(name, out TestProfile? profile) ? profile : null;
        }

        /// <inheritdoc />
        public void SaveProfile(TestProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ValidateProfileName(profile.ProfileName);

            // 拒绝写入未注册模块目录（空 ModuleId = 遗留根目录，允许）
            if (!string.IsNullOrWhiteSpace(profile.ModuleId) && !_sectionRegistry.IsRegistered(profile.ModuleId))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_UnknownModuleProfile"], profile.ModuleId));
            }

            lock (_ioLock)
            {
                // 已存在则继承创建信息并自增版本
                if (_cache.TryGetValue(profile.ProfileName, out TestProfile? existing))
                {
                    profile.CreatedAt = existing.CreatedAt;
                    profile.Version = existing.Version + 1;
                }

                profile.ModifiedAt = DateTime.Now;

                string filePath = GetProfileFilePath(profile.ProfileName, profile.ModuleId);
                WriteJsonAtomic(filePath, profile);

                _cache[profile.ProfileName] = profile;
            }

            OnProfilesChanged();
        }

        /// <inheritdoc />
        public TestProfile Create(string moduleId, string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ValidateProfileName(name);

            if (!string.IsNullOrWhiteSpace(moduleId) && !_sectionRegistry.IsRegistered(moduleId))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_UnknownModuleProfile"], moduleId));
            }

            return new TestProfile
            {
                ProfileName = name,
                ModuleId = moduleId ?? string.Empty,
                ModuleSection = _sectionRegistry.CreateDefaultSection(moduleId),
            };
        }

        /// <inheritdoc />
        public bool DeleteProfile(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            bool removed;
            lock (_ioLock)
            {
                // 先取 缓存中的归属模块以定位分区目录（缓存缺失时回退遗留根目录）
                string moduleId = _cache.TryGetValue(name, out TestProfile? target) ? target.ModuleId : string.Empty;
                removed = _cache.TryRemove(name, out _);
                if (!removed)
                {
                    return false;
                }

                string filePath = GetProfileFilePath(name, moduleId);
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }
            }

            OnProfilesChanged();
            return true;
        }

        /// <inheritdoc />
        public bool Exists(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return _cache.ContainsKey(name);
        }

        /// <inheritdoc />
        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException(LanguageManager.Instance["EXC_ProfileFileNotFound"], filePath);
            }

            string json = File.ReadAllText(filePath);
            List<TestProfile> profiles;

            // 兼容两种格式：档案数组（多档案批量导出）与单个档案对象（旧导出 / 单档案文件）
            if (json.TrimStart().StartsWith('['))
            {
                profiles = ProfileJson.Deserialize<List<TestProfile>>(json) ?? [];
            }
            else
            {
                profiles = [DeserializeProfile(json)];
            }

            if (profiles.Count == 0)
            {
                throw new InvalidDataException(LanguageManager.Instance["EXC_ProfileContentInvalid"]);
            }

            return profiles;
        }

        /// <inheritdoc />
        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            if (names is null || names.Count == 0)
            {
                throw new ArgumentException(LanguageManager.Instance["EXC_ProfileNameEmpty"]);
            }

            List<TestProfile> profiles = [];
            foreach (string name in names)
            {
                TestProfile? profile = GetProfile(name)
                    ?? throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_ProfileNotFound"], name));
                profiles.Add(profile);
            }

            string json = ProfileJson.Serialize(profiles);
            WriteTextAtomic(filePath, json);
        }

        #region 私有

        private void LoadAll()
        {
            if (!Directory.Exists(ProfilesDirectory))
            {
                Directory.CreateDirectory(ProfilesDirectory);
                return;
            }

            // 根目录：遗留/未分类档案（moduleId = 空）
            LoadFromDirectory(ProfilesDirectory, moduleId: string.Empty);

            // 一级子目录：按模块分区（目录名即 ModuleId）
            foreach (string dir in Directory.GetDirectories(ProfilesDirectory))
            {
                LoadFromDirectory(dir, Path.GetFileName(dir));
            }
        }

        private void LoadFromDirectory(string directory, string moduleId)
        {
            foreach (string file in Directory.GetFiles(directory, "*.json"))
            {
                try
                {
                    TestProfile profile = DeserializeProfile(File.ReadAllText(file));
                    if (string.IsNullOrWhiteSpace(profile.ModuleId))
                    {
                        profile.ModuleId = moduleId;
                    }

                    if (!string.IsNullOrWhiteSpace(profile.ProfileName))
                    {
                        // 名称全局唯一（先到先得）；跨模块同名档案属罕见场景，后续按模块查询时区分
                        _cache.TryAdd(profile.ProfileName, profile);
                    }
                }
                catch (Exception ex)
                {
                    // 单个档案损坏不影响其他档案加载
                    System.Diagnostics.Debug.WriteLine(string.Format(LanguageManager.Instance["LOG_ProfileLoadFailed"], file, ex.Message));
                }
            }
        }

        private string GetProfileDirectory(string moduleId)
        {
            return string.IsNullOrWhiteSpace(moduleId)
                ? ProfilesDirectory
                : Path.Combine(ProfilesDirectory, SanitizeModuleSegment(moduleId));
        }

        private string GetProfileFilePath(string name, string moduleId)
        {
            return Path.Combine(GetProfileDirectory(moduleId), $"{name}.json");
        }

        /// <summary>将 ModuleId 清洗为合法目录段（替换非法路径字符与分隔符）。</summary>
        private static string SanitizeModuleSegment(string moduleId)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                moduleId = moduleId.Replace(c, '_');
            }

            return moduleId.Replace('/', '_').Replace('\\', '_');
        }

        private static TestProfile DeserializeProfile(string json)
        {
            TestProfile? profile = ProfileJson.Deserialize<TestProfile>(json)
                ?? throw new InvalidDataException(LanguageManager.Instance["EXC_ProfileContentInvalid"]);

            return profile;
        }

        /// <summary>
        /// 原子写入：先写 .tmp 临时文件，再替换目标文件（目标不存在时直接移动）
        /// </summary>
        private static void WriteJsonAtomic(string filePath, TestProfile profile)
        {
            string json = ProfileJson.Serialize(profile);
            WriteTextAtomic(filePath, json);
        }

        /// <summary>
        /// 原子写入文本内容：先写 .tmp 临时文件，再替换目标文件（目标不存在时直接移动）
        /// </summary>
        private static void WriteTextAtomic(string filePath, string content)
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = filePath + ".tmp";

            File.WriteAllText(tempPath, content);

            if (File.Exists(filePath))
            {
                File.Replace(tempPath, filePath, null);
            }
            else
            {
                File.Move(tempPath, filePath);
            }
        }

        /// <summary>
        /// 档案名称合法性校验（文件系统非法字符 + 保留名）
        /// </summary>
        private static void ValidateProfileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException(LanguageManager.Instance["EXC_ProfileNameEmpty"]);
            }

            char[] invalidChars = Path.GetInvalidFileNameChars();
            if (name.IndexOfAny(invalidChars) >= 0)
            {
                throw new ArgumentException(string.Format(LanguageManager.Instance["EXC_ProfileNameIllegal"], name));
            }
        }

        #endregion
    }
}
