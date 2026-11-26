using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Utils;

namespace AppFramework.Core.Config.DataAccess
{
    /// <summary>
    /// 配置文件的 json 读写。写入采用「临时文件 + 原子替换」，避免写入过程中崩溃导致配置文件损坏；
    /// 读写均带文件占用重试。
    /// <para>
    /// 【序列化器】H7-C 档已从 Newtonsoft 切到 System.Text.Json，磁盘格式不变（PascalCase、缩进可选、
    /// 无 <c>$type</c>）。原先四条 <c>JsonSerializerSettings</c> 的去向：
    /// <c>TypeNameHandling</c> —— 一直是 None，本就不写类型名，STJ 默认等价，属性已从 <see cref="ConfigOptions"/> 摘除；
    /// <c>ObjectCreationHandling.Replace</c> —— 配置模型的集合属性全是 <c>{ get; set; }</c>，STJ 会新建实例再赋值，
    /// 不会被追加进属性初始化器的默认项，无需等价设置；
    /// <c>AllowNonPublicDefaultConstructor</c> —— 配置模型无非公共无参构造，属无效设置；
    /// <c>ReferenceLoopHandling.Ignore</c> —— STJ 无等价项（成环直接抛），配置模型无回引用，若将来出现回引用
    /// 会在写入时抛 <c>InvalidOperationException</c> 并由调用方的损坏兜底分支处理，届时要显式加 <c>[JsonIgnore]</c>。
    /// </para>
    /// <para>
    /// 【多态需求】如需在配置类里保留接口/抽象类型的具体类型，不再通过本类的全局设置解决，
    /// 请改用 STJ 的契约式多态（<c>[JsonPolymorphic]</c> + <c>[JsonDerivedType]</c> 显式登记派生类型），
    /// 它天然不受「json 里写任意类型名」的反序列化攻击面约束。
    /// </para>
    /// </summary>
    internal sealed class ConfigFileStorage
    {
        private const int RetryCount = 3;
        private const int RetryDelayMilliseconds = 50;

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly ConfigOptions _options;
        private readonly ConfigPathProvider _paths;
        private readonly JsonSerializerOptions _jsonOptions;

        public ConfigFileStorage(ConfigOptions options, ConfigPathProvider paths)
        {
            _options = options;
            _paths = paths;
            _jsonOptions = CreateOptions();
        }

        private JsonSerializerOptions CreateOptions()
        {
            JsonSerializerOptions jsonOptions = new()
            {
                // 由 ConfigOptions.Indented 决定：默认 true，便于人工查看和编辑配置文件
                WriteIndented = _options.Indented,
                // 读侧大小写不敏感：Newtonsoft 默认就是这样（先精确匹配、再忽略大小写），
                // 现场配置文件常被人工编辑过（把 Theme 写成 theme），不加这项会让老文件里的值静默丢失
                PropertyNameCaseInsensitive = true,
                // 磁盘上不写类型名（等价于迁移前的 TypeNameHandling.None）；万一读到写着 $type 的
                // 不受信任内容，也只当成普通 json 处理，绝不按类型名反射构造任何对象
                UnknownTypeHandling = JsonUnknownTypeHandling.JsonElement,
            };
            jsonOptions.Converters.Add(new CultureInfoJsonConverter());
            jsonOptions.Converters.Add(new JsonObjectJsonConverter());
            return jsonOptions;
        }

        /// <summary>
        /// 读取并反序列化配置文件。文件不存在时由调用方处理，此处会抛出 <see cref="FileNotFoundException"/>
        /// </summary>
        public T Read<T>(string filePath) where T : class, new()
        {
            string json = Retry(() =>
            {
                using StreamReader reader = new(filePath, Encoding.UTF8);
                return reader.ReadToEnd();
            });

            T? value = JsonSerializer.Deserialize<T>(json, _jsonOptions);
            return value ?? new T();
        }

        /// <summary>
        /// 序列化并原子写入配置文件
        /// </summary>
        public void Write(string filePath, object value)
        {
            ArgumentNullException.ThrowIfNull(value);

            _paths.EnsureDirectoryExists(filePath);
            string json = JsonSerializer.Serialize(value, _jsonOptions);

            string tempPath = filePath + ".tmp";
            try
            {
                Retry(() =>
                {
                    File.WriteAllText(tempPath, json, Utf8NoBom);
                    return 0;
                });

                Retry(() =>
                {
                    ReplaceFile(tempPath, filePath);
                    return 0;
                });
            }
            catch (Exception)
            {
                TryDelete(tempPath);
                throw;
            }
        }

        /// <summary>
        /// 通过 JSON 往返生成配置实例的深拷贝，复用与磁盘读写完全相同的 <see cref="_jsonOptions"/>
        /// （含 <c>CultureInfoJsonConverter</c> / <c>JsonObjectJsonConverter</c>），故副本与「存盘再读回」逐字等价。
        /// 供 <c>ConfigManager.Get&lt;T&gt;</c> 做防御性拷贝（F2/K8）：调用方拿到的是副本，就地修改不再污染内存缓存
        /// 及其他读取方。仅复制可序列化状态；配置类里的表达式计算成员（如 <c>GetValue</c>）本就不落盘、无需复制。
        /// </summary>
        public T Clone<T>(T value) where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(value);
            string json = JsonSerializer.Serialize(value, _jsonOptions);
            return JsonSerializer.Deserialize<T>(json, _jsonOptions) ?? new T();
        }

        /// <summary>
        /// 异步读取并反序列化配置文件。文件不存在时由调用方处理，此处会抛出 <see cref="FileNotFoundException"/>
        /// </summary>
        public async Task<T> ReadAsync<T>(string filePath, CancellationToken cancellationToken = default) where T : class, new()
        {
            string json = await RetryAsync(async () =>
            {
                using StreamReader reader = new(filePath, Encoding.UTF8);
                return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            T? value = JsonSerializer.Deserialize<T>(json, _jsonOptions);
            return value ?? new T();
        }

        /// <summary>
        /// 异步序列化并原子写入配置文件
        /// </summary>
        public async Task WriteAsync(string filePath, object value, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(value);

            _paths.EnsureDirectoryExists(filePath);
            string json = JsonSerializer.Serialize(value, _jsonOptions);

            string tempPath = filePath + ".tmp";
            try
            {
                await RetryAsync(async () =>
                {
                    await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
                    return 0;
                }, cancellationToken).ConfigureAwait(false);

                // File.Replace / File.Move 没有异步等价 API，属于元数据操作，耗时可忽略
                await RetryAsync(() =>
                {
                    ReplaceFile(tempPath, filePath);
                    return Task.FromResult(0);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                TryDelete(tempPath);
                throw;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // 清理临时文件失败不影响主流程
            }
        }

        private static void ReplaceFile(string sourcePath, string destinationPath)
        {
            if (File.Exists(destinationPath))
            {
                try
                {
                    File.Replace(sourcePath, destinationPath, null);
                    return;
                }
                catch (Exception)
                {
                    // 目标为只读、跨卷或文件系统不支持替换时，退化为删除后移动
                }
                File.Delete(destinationPath);
            }
            File.Move(sourcePath, destinationPath);
        }

        /// <summary>
        /// 同步读写重试（阶段 4 D2：循环本体收口到 <see cref="RetryPolicy"/>）。
        /// 此处保留同步等待而非 <c>Task.Delay</c>（阶段 4 D4a 核查结论）：
        /// 本方法只服务 <c>Read</c>/<c>Write</c> 这条同步合同（<c>ConfigManager.Get&lt;T&gt;</c> / <c>Save&lt;T&gt;</c> 的同步入口），
        /// 若在这里改成 await，就得让调用链一并 async 化，而那会反过来把异步实现包成 sync-over-async——
        /// 正是阶段 4 D1 在清除的反模式。异步方 <see cref="RetryAsync{T}"/> 走 <c>await Task.Delay</c>，两条链各自正确。
        /// </summary>
        private static T Retry<T>(Func<T> action) =>
            RetryPolicy.Retry(action, RetryCount, RetryDelayMilliseconds, IsRetryable);

        private static async Task<T> RetryAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken) =>
            await RetryPolicy.RetryAsync(action, RetryCount, RetryDelayMilliseconds, IsRetryable, cancellationToken).ConfigureAwait(false);

        /// <summary>可重试判据：文件被占用（<see cref="IOException"/>）与目录/文件权限（<see cref="UnauthorizedAccessException"/>）</summary>
        private static bool IsRetryable(Exception ex) => ex is IOException or UnauthorizedAccessException;
    }
}
