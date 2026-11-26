using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// D2「ConfigManager 可替换门面」的行为验证（落码后应为绿）。
///
/// 手法：以「目录隔离的真实 ConfigManager」作顶替探针，而非手写 IConfigManager 全部成员——
/// 探针本身是可正常工作的实现（关掉文件监视、指向临时目录），足以证明门面顶替/回落语义，
/// 又不引入 30+ 成员的替身桩带来的签名漂移风险。
///
/// 断言以引用同一性为核心（<see cref="Assert.Same"/>）：Instance 返回的就是探针对象本身，
/// 即静态访问点确已改指替身；SetProvider(null) 后不再是探针且回落框架真实实现。
/// 标注 [Collection] 与任何可能读全局 Instance 的用例序列化（当前无此类读者，显式标注以防未来竞态）。
/// </summary>
[Collection("ConfigManagerFacade")]
public sealed class ConfigManagerFacadeBehaviorTests : IDisposable
{
    private readonly string _baseDir =
        Path.Combine(Path.GetTempPath(), "appfw-cfg-facade", Guid.NewGuid().ToString("N"));

    [Fact]
    public void SetProvider_ReplacesInstance_AndNullRestoresDefault()
    {
        Directory.CreateDirectory(_baseDir);
        var probe = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _baseDir,
            EnableFileWatcher = false,
        });

        try
        {
            ConfigManager.SetProvider(probe);

            // 门面路由到探针的证据：Instance 返回的就是探针对象本身
            Assert.Same(probe, ConfigManager.Instance);
        }
        finally
        {
            ConfigManager.SetProvider(null);
            probe.Dispose();
        }

        // 传 null 恢复：不再是探针，且回落到框架真实实现（惰性默认 ConfigManager）
        Assert.NotSame(probe, ConfigManager.Instance);
        Assert.IsAssignableFrom<ConfigManager>(ConfigManager.Instance);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_baseDir))
            {
                Directory.Delete(_baseDir, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理尽力而为，不影响用例结论
        }
    }
}
