using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// 配置管理器（<see cref="ConfigManager"/>）的 C10/C11 关键行为：默认生成、读写回环、
/// 损坏自愈（备份 + 回退默认 + <c>ConfigLoadFailed</c> 事件）、加载后校验告警、原子写不留临时文件。
///
/// 为什么值得测：配置文件是现场行为的输入；「损坏不炸、回退默认并留 .corrupt 备份」
/// 与「校验失败走同一告警路径」都是阶段 C 刻意实现的自愈语义，回归后会在现场静默丢配置。
///
/// 使用独立临时目录，不依赖 UI/数据库；每个测试方法各得一份（xunit 每测试新建实例）。
/// </summary>
public sealed class ConfigManagerTests : IDisposable
{
    private readonly string _baseDir;

    public ConfigManagerTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "appfw-config-tests", Guid.NewGuid().ToString("N"));
    }

    private ConfigManager CreateManager() =>
        new(new ConfigOptions
        {
            BaseDirectory = _baseDir,
            EnableFileWatcher = false,
            BackupCorruptedFile = true,
        });

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_baseDir))
            {
                Directory.Delete(_baseDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public void FirstGet_GeneratesDefaultFile()
    {
        using ConfigManager manager = CreateManager();

        SimpleConfig value = manager.Get<SimpleConfig>();
        string path = manager.GetFilePath<SimpleConfig>();

        Assert.Equal("default-name", value.Name);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void SetThenReload_RoundTrips()
    {
        using ConfigManager manager = CreateManager();

        manager.Set(new SimpleConfig { Name = "svc", Port = 9000 });
        SimpleConfig reloaded = manager.Reload<SimpleConfig>();

        Assert.Equal("svc", reloaded.Name);
        Assert.Equal(9000, reloaded.Port);
    }

    [Fact]
    public void CorruptedFile_FiresEvent_BackupsAndFallsBackToDefault()
    {
        using ConfigManager manager = CreateManager();

        manager.Set(new SimpleConfig { Name = "keep" });
        string path = manager.GetFilePath<SimpleConfig>();
        File.WriteAllText(path, "{ this is not valid json ");

        ConfigLoadFailedEventArgs? captured = null;
        manager.ConfigLoadFailed += (_, e) => captured = e;

        SimpleConfig result = manager.Reload<SimpleConfig>();

        Assert.NotNull(captured);
        Assert.Equal(typeof(SimpleConfig), captured!.ConfigType);
        Assert.Equal("default-name", result.Name);
        Assert.NotEmpty(Directory.GetFiles(_baseDir, "*.corrupt-*.bak", SearchOption.AllDirectories));
    }

    [Fact]
    public void ValidationFailure_FiresEventOnLoad_ButKeepsLoadedValue()
    {
        using ConfigManager manager = CreateManager();

        manager.Get<ValidatedConfig>(); // 生成默认文件（Max=10）
        string path = manager.GetFilePath<ValidatedConfig>();
        File.WriteAllText(path, "{\"Max\":-5}"); // 反序列化成功但校验不通过

        ConfigLoadFailedEventArgs? captured = null;
        manager.ConfigLoadFailed += (_, e) => captured = e;

        ValidatedConfig result = manager.Reload<ValidatedConfig>();

        Assert.Equal(-5, result.Max); // 值仍被载入（非回退默认）
        Assert.NotNull(captured);     // 校验失败走同一告警路径
    }

    [Fact]
    public void AtomicWrite_LeavesNoTempFile()
    {
        using ConfigManager manager = CreateManager();

        manager.Set(new SimpleConfig { Name = "x", Port = 1 });
        string path = manager.GetFilePath<SimpleConfig>();

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    // ===== F2/K8：Get 深拷贝 vs Peek 作用域只读回调 =====

    [Fact]
    public void Get_ReturnsDeepCopy_TwoCallsAreDifferentInstances()
    {
        using ConfigManager manager = CreateManager();

        manager.Get<SimpleConfig>(); // 生成默认并入库

        Assert.NotSame(manager.Get<SimpleConfig>(), manager.Get<SimpleConfig>());
    }

    [Fact]
    public void Get_MutatingReturnedCopy_DoesNotPolluteCache()
    {
        using ConfigManager manager = CreateManager();

        SimpleConfig copy = manager.Get<SimpleConfig>();
        copy.Name = "mutated";
        copy.Port = 12345;

        // 再次 Get 与 Peek 作用域回调都应看到未被污染的缓存原值。
        Assert.Equal("default-name", manager.Get<SimpleConfig>().Name);
        Assert.Equal(8080, manager.Peek<SimpleConfig, int>(c => c.Port));
    }

    [Fact]
    public void Get_DeepCopiesNestedCollection_MutationIsolated()
    {
        using ConfigManager manager = CreateManager();

        ListConfig first = manager.Get<ListConfig>();
        first.Items.Add("c"); // 改副本的嵌套列表

        ListConfig second = manager.Get<ListConfig>();
        Assert.Equal(3, first.Items.Count);   // 副本反映修改
        Assert.Equal(2, second.Items.Count);  // 缓存里仍是默认两项
        Assert.NotSame(first.Items, second.Items);
    }

    [Fact]
    public void Peek_ReadsThroughScopedCallback_SeesCachedStateWithoutCopy()
    {
        using ConfigManager manager = CreateManager();
        manager.Set(new SimpleConfig { Name = "svc", Port = 9000 });

        // 回调直接读缓存本体（无需 Reload），且只回传派生值。
        Assert.Equal("svc", manager.Peek<SimpleConfig, string>(c => c.Name));
        Assert.Equal(9000, manager.Peek<SimpleConfig, int>(c => c.Port));
        // 嵌套集合在回调内计数，不拷贝整个列表。
        Assert.Equal(2, manager.Peek<ListConfig, int>(c => c.Items.Count));
    }

    [Fact]
    public async Task GetAsync_ReturnsDeepCopy_TwoCallsAreDifferentInstances()
    {
        using ConfigManager manager = CreateManager();

        SimpleConfig a = await manager.GetAsync<SimpleConfig>();
        SimpleConfig b = await manager.GetAsync<SimpleConfig>();
        Assert.NotSame(a, b); // Get 交副本
    }

    [Fact]
    public async Task PeekAsync_ReadsThroughScopedCallback_SeesCachedState()
    {
        using ConfigManager manager = CreateManager();
        manager.Set(new SimpleConfig { Name = "async" });

        Assert.Equal("async", await manager.PeekAsync<SimpleConfig, string>(c => c.Name));
    }

    // ===== 测试用配置类型 =====

    public sealed class SimpleConfig
    {
        public string Name { get; set; } = "default-name";
        public int Port { get; set; } = 8080;
    }

    public sealed class ListConfig
    {
        public List<string> Items { get; set; } = ["a", "b"];
    }

    public sealed class ValidatedConfig : IConfigItem
    {
        public int Max { get; set; } = 10;

        public void ResetToDefault() => Max = 10;

        public IEnumerable<string> Validate() => Max < 0 ? ["Max 不能为负"] : [];
    }
}
