using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;

namespace AppFramework.Core.Config.Service
{
    /// <summary>
    /// 软件通用配置管理。
    /// 以 json 文件存储，每个配置类对应一个独立文件；配置缓存在内存中，仅在配置文件被外部修改时同步。
    /// 所有方法的 path 参数均支持自定义存储位置，可传入目录或完整的 json 文件路径，为空时使用默认位置。
    /// 每个涉及文件读写的方法都提供 Async 版本，两者共用同一把按文件划分的锁，可安全混用。
    /// </summary>
    public interface IConfigManager : IDisposable
    {
        /// <summary>
        /// 实际生效的配置根目录
        /// </summary>
        string BaseDirectory { get; }

        /// <summary>
        /// 实际生效的数据库根目录
        /// </summary>
        string BaseDatabaseDirectory { get; }

        /// <summary>
        /// 配置文件被外部修改、创建或删除时触发。触发后内存缓存已失效，再次读取即可获得最新配置。
        /// 回调在线程池线程上执行，更新 UI 需自行切换线程。
        /// </summary>
        event EventHandler<ConfigChangedEventArgs>? ConfigChanged;

        /// <summary>
        /// 配置读取失败时触发（文件损坏、反序列化异常等）。失败后返回默认配置实例，不抛出异常。
        /// 回调在线程池线程上执行，更新 UI 需自行切换线程。
        /// </summary>
        event EventHandler<ConfigLoadFailedEventArgs>? ConfigLoadFailed;

        /// <summary>
        /// 读取强类型配置，返回内存缓存的<strong>深拷贝副本</strong>（经 JSON 往返，与存盘再读回逐字等价）。
        /// 优先命中内存缓存，仅在缓存失效（配置文件被修改）时才重新读取文件；配置文件不存在时自动生成默认配置。
        /// 因返回的是副本，调用方可安全就地修改再配合 <see cref="Set{T}"/> / <see cref="Update{T}"/> 写回，
        /// 不会影响内存缓存或其他读取方（这是 F2/K8 要消除的“共享引用交叉污染”）。
        /// 若只是<strong>高频读取且不修改</strong>（逐通道/逐帧/轮询），请改用 <see cref="Peek{T,TResult}"/>（作用域只读回调）以免每次拷贝开销。
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        T Get<T>(string? path = null) where T : class, new();

        /// <summary>
        /// <see cref="Get{T}"/> 的异步版本（同样返回深拷贝副本）
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<T> GetAsync<T>(string? path = null, CancellationToken cancellationToken = default) where T : class, new();

        /// <summary>
        /// 在文件锁内以<strong>作用域只读回调</strong>方式读取强类型配置：把内存缓存实例交给 <paramref name="reader"/>
        /// 计算，并只回传<strong>派生结果</strong> <typeparamref name="TResult"/>；实例引用本身绝不返回。
        /// 因此调用方<strong>无法拿到、存字段或跨 await 持有缓存本体</strong>——从编译器层面阻断“取出后延后/跨线程就地改”
        /// 这类共享引用污染（K8 的强约束形态，而非仅靠文档约定）。同时不拷贝整个对象，高频路径无拷贝开销。
        /// <para>
        /// 用法：<c>manager.Peek&lt;SoftwareSettings, int&gt;(s =&gt; s.StandbyPollIntervalMs)</c>。
        /// 契约：<paramref name="reader"/> 内也只应读取、不应修改传入实例（它仍是缓存本体）；需编辑后写回请用
        /// <see cref="Get{T}"/>（深拷贝副本）或 <see cref="Update{T}"/>。若需多个值，把读取都放进同一次回调里完成。
        /// </para>
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <typeparam name="TResult">从配置计算出的结果类型</typeparam>
        /// <param name="reader">在锁内接收缓存实例、返回派生结果的只读委托</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        TResult Peek<T, TResult>(Func<T, TResult> reader, string? path = null) where T : class, new();

        /// <summary>
        /// <see cref="Peek{T,TResult}"/> 的异步版本（锁内异步加载后同步执行只读回调，实例同样不逃逸）
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <typeparam name="TResult">从配置计算出的结果类型</typeparam>
        /// <param name="reader">在锁内接收缓存实例、返回派生结果的只读委托</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<TResult> PeekAsync<T, TResult>(Func<T, TResult> reader, string? path = null, CancellationToken cancellationToken = default) where T : class, new();

        /// <summary>
        /// 写入强类型配置，同时刷新内存缓存
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="value">配置实例</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        void Set<T>(T value, string? path = null) where T : class, new();

        /// <summary>
        /// <see cref="Set{T}"/> 的异步版本
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="value">配置实例</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task SetAsync<T>(T value, string? path = null, CancellationToken cancellationToken = default) where T : class, new();

        /// <summary>
        /// 读取配置、执行修改并立即写回，整个过程在同一把文件锁内完成，适用于只改动少量属性的场景
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="update">修改委托</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <returns>修改后的配置实例</returns>
        T Update<T>(Action<T> update, string? path = null) where T : class, new();

        /// <summary>
        /// <see cref="Update{T}"/> 的异步版本
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="update">修改委托</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>修改后的配置实例</returns>
        Task<T> UpdateAsync<T>(Action<T> update, string? path = null, CancellationToken cancellationToken = default) where T : class, new();

        /// <summary>
        /// 强制从文件重新加载指定配置，忽略内存缓存
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        T Reload<T>(string? path = null) where T : class, new();

        /// <summary>
        /// <see cref="Reload{T}"/> 的异步版本
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<T> ReloadAsync<T>(string? path = null, CancellationToken cancellationToken = default) where T : class, new();

        /// <summary>
        /// 将配置恢复为默认值并写入文件。要求配置类实现 <see cref="IConfigItem"/>
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <returns>恢复默认值后的配置实例</returns>
        T Reset<T>(string? path = null) where T : class, IConfigItem, new();

        /// <summary>
        /// <see cref="Reset{T}"/> 的异步版本
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>恢复默认值后的配置实例</returns>
        Task<T> ResetAsync<T>(string? path = null, CancellationToken cancellationToken = default) where T : class, IConfigItem, new();

        /// <summary>
        /// 使所有已缓存的配置失效，下次读取时重新加载。纯内存操作，无异步版本。
        /// </summary>
        void InvalidateAll();

        /// <summary>
        /// 获取指定配置类对应的 json 文件完整路径。纯内存操作，无异步版本。
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        string GetFilePath<T>(string? path = null) where T : class, new();

        /// <summary>
        /// 判断指定配置当前是否已缓存在内存中且未失效。纯内存操作，无异步版本。
        /// </summary>
        /// <typeparam name="T">配置类</typeparam>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        bool IsCached<T>(string? path = null) where T : class, new();

        /// <summary>
        /// 读取自定义键值对配置
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <returns>配置值，不存在时返回 null</returns>
        object? GetValue(string section, string key, string? path = null);

        /// <summary>
        /// <see cref="GetValue"/> 的异步版本
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>配置值，不存在时返回 null</returns>
        Task<object?> GetValueAsync(string section, string key, string? path = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 读取自定义键值对配置并转换为指定类型。转换失败或不存在时返回默认值。
        /// </summary>
        /// <typeparam name="TValue">目标类型</typeparam>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="defaultValue">默认值</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        TValue? GetValue<TValue>(string section, string key, TValue? defaultValue = default, string? path = null);

        /// <summary>
        /// <see cref="GetValue{TValue}"/> 的异步版本
        /// </summary>
        /// <typeparam name="TValue">目标类型</typeparam>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="defaultValue">默认值</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<TValue?> GetValueAsync<TValue>(string section, string key, TValue? defaultValue = default, string? path = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 写入自定义键值对配置。区块或键不存在时自动创建。
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="value">配置值</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        void SetValue(string section, string key, object? value, string? path = null);

        /// <summary>
        /// <see cref="SetValue"/> 的异步版本
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="value">配置值</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task SetValueAsync(string section, string key, object? value, string? path = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 判断自定义键值对配置是否存在
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        bool ContainsValue(string section, string key, string? path = null);

        /// <summary>
        /// <see cref="ContainsValue"/> 的异步版本
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<bool> ContainsValueAsync(string section, string key, string? path = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 删除自定义键值对配置
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <returns>是否删除成功</returns>
        bool RemoveValue(string section, string key, string? path = null);

        /// <summary>
        /// <see cref="RemoveValue"/> 的异步版本
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="key">键名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>是否删除成功</returns>
        Task<bool> RemoveValueAsync(string section, string key, string? path = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取指定区块下所有键值对的快照
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        IReadOnlyDictionary<string, object?> GetSection(string section, string? path = null);

        /// <summary>
        /// <see cref="GetSection"/> 的异步版本
        /// </summary>
        /// <param name="section">区块名</param>
        /// <param name="path">自定义存储位置，可为目录或完整 json 文件路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<IReadOnlyDictionary<string, object?>> GetSectionAsync(string section, string? path = null, CancellationToken cancellationToken = default);
    }
}
