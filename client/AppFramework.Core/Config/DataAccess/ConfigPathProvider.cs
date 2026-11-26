using System.Collections.Concurrent;
using System.Reflection;
using AppFramework.Core.Config.Model;

namespace AppFramework.Core.Config.DataAccess
{
    /// <summary>
    /// 解析配置文件路径：根目录 + 类名（或 <see cref="ConfigFileAttribute"/> 指定的文件名）
    /// </summary>
    internal sealed class ConfigPathProvider
    {
        private const string JsonExtension = ".json";

        private static readonly ConcurrentDictionary<Type, string> FileNameCache = new();
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

        /// <summary>
        /// 实际生效的配置根目录
        /// </summary>
        public string BaseDirectory { get; }

        public string BaseDatabaseDirectory { get; }

        public ConfigPathProvider(ConfigOptions options)
        {
            BaseDirectory = string.IsNullOrWhiteSpace(options.BaseDirectory)
                ? ConfigOptions.DefaultBaseDirectory
                : Path.GetFullPath(options.BaseDirectory);
            BaseDatabaseDirectory = string.IsNullOrWhiteSpace(options.BaseDatabaseDirectory)
                ? ConfigOptions.DefaultBaseDatabaseDirectory
                : Path.GetFullPath(options.BaseDatabaseDirectory);
        }

        /// <summary>
        /// 获取配置类对应的 json 文件名
        /// </summary>
        public string GetFileName(Type configType)
        {
            return FileNameCache.GetOrAdd(configType, ResolveFileName);
        }

        /// <summary>
        /// 解析配置文件完整路径。
        /// <paramref name="path"/> 为空时使用默认位置；否则可传入目录或完整的 json 文件路径。
        /// </summary>
        public string ResolveFilePath(Type configType, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return Path.Combine(BaseDirectory, GetFileName(configType));
            }

            string fullPath = Path.GetFullPath(path);
            if (fullPath.EndsWith(JsonExtension, StringComparison.OrdinalIgnoreCase))
            {
                return fullPath;
            }
            return Path.Combine(fullPath, GetFileName(configType));
        }

        /// <summary>
        /// 确保配置文件所在目录存在
        /// </summary>
        public void EnsureDirectoryExists(string filePath)
        {
            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        private static string ResolveFileName(Type configType)
        {
            string? name = configType.GetCustomAttribute<ConfigFileAttribute>()?.FileName;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = configType.Name;
            }

            name = Sanitize(name);
            if (!name.EndsWith(JsonExtension, StringComparison.OrdinalIgnoreCase))
            {
                name += JsonExtension;
            }
            return name;
        }

        private static string Sanitize(string name)
        {
            char[] chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(InvalidFileNameChars, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }
            return new string(chars);
        }
    }
}
