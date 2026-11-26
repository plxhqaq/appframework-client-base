using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Service.Cache
{
    /// <summary>
    /// 通用磁盘缓存服务实现。
    /// 按 <see cref="DiskCacheItem.Category"/> 在基础目录下创建子目录隔离存储，
    /// 线程安全。
    /// </summary>
    public sealed class DiskCacheService : IDiskCacheService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly string _baseDirectory;
        private readonly object _lock = new();

        /// <summary>
        /// 创建磁盘缓存服务
        /// </summary>
        /// <param name="baseDirectory">缓存基础目录（绝对路径），各分类在此目录下创建子目录</param>
        public DiskCacheService(string baseDirectory)
        {
            _baseDirectory = baseDirectory;
            if (!Directory.Exists(_baseDirectory))
            {
                Directory.CreateDirectory(_baseDirectory);
            }
        }

        /// <inheritdoc />
        public string Save(DiskCacheItem item)
        {
            lock (_lock)
            {
                string dir = GetCategoryDirectory(item.Category);
                string fileName = $"{item.Timestamp:D19}_{Guid.NewGuid():N}.json";
                string filePath = Path.Combine(dir, fileName);
                string json = JsonSerializer.Serialize(item, JsonOptions);
                File.WriteAllText(filePath, json);
                return fileName;
            }
        }

        /// <inheritdoc />
        public List<DiskCacheItem> LoadAll(string category)
        {
            lock (_lock)
            {
                string dir = GetCategoryDirectory(category);
                List<DiskCacheItem> items = [];
                string[] files = Directory.GetFiles(dir, "*.json")
                    .OrderBy(f => Path.GetFileName(f))
                    .ToArray();

                foreach (string file in files)
                {
                    try
                    {
                        string json = File.ReadAllText(file);
                        DiskCacheItem? item = JsonSerializer.Deserialize<DiskCacheItem>(json, JsonOptions);
                        if (item is not null)
                        {
                            item.FileName = Path.GetFileName(file);
                            items.Add(item);
                        }
                    }
                    catch
                    {
                        // 跳过损坏的缓存文件
                    }
                }
                return items;
            }
        }

        /// <inheritdoc />
        public void Delete(string category, string fileName)
        {
            lock (_lock)
            {
                string dir = GetCategoryDirectory(category);
                string filePath = Path.Combine(dir, fileName);
                if (File.Exists(filePath))
                {
                    try
                    {
                        File.Delete(filePath);
                    }
                    catch
                    {
                        // 删除失败时忽略，下次重试
                    }
                }
            }
        }

        /// <inheritdoc />
        public void Clear(string category)
        {
            lock (_lock)
            {
                string dir = GetCategoryDirectory(category);
                string[] files = Directory.GetFiles(dir, "*.json");
                foreach (string file in files)
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // 忽略删除失败
                    }
                }
            }
        }

        /// <inheritdoc />
        public int Count(string category)
        {
            lock (_lock)
            {
                string dir = GetCategoryDirectory(category);
                return Directory.GetFiles(dir, "*.json").Length;
            }
        }

        /// <summary>
        /// 获取指定分类的子目录路径，不存在时自动创建
        /// </summary>
        private string GetCategoryDirectory(string category)
        {
            string dir = Path.Combine(_baseDirectory, category);
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }
    }
}
