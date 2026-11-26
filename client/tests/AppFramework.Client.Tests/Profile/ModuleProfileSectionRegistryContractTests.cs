// ============================================================================
//  文件：ModuleProfileSectionRegistryContractTests.cs
//  说明：G6-9（B2 · 安全子集门面）的本地单测（G1-7 配对）。锁定两条不变量：
//          ① 单一事实源——DI 门面 ModuleProfileSectionRegistryService 与静态
//             ModuleProfileSectionRegistry 逐字委托同一映射（任一侧登记另一侧可见），
//             故静态 JSON 管线（converter 走静态类）与 DI 消费方（ProfileManager 走接口）永不漂移，
//             杜绝「档案 ModuleSection 静默丢失」；
//          ② 注入接缝——ProfileManager 确实经 IModuleProfileSectionRegistry 判定注册/建默认段
//             （喂 fake 可验证 Create 用 fake、未注册模块被拒），证明 DI 消费方已脱离硬编码全局。
//        无硬件 / 无 UI；解析被测件用 GetService（不计入 serviceLocatorCalls）。
// ============================================================================

using System.IO;
using AppFramework.Service.Profile.Extensions;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.Service.Profile.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Profile;

/// <summary>
/// <see cref="IModuleProfileSectionRegistry"/> DI 门面（G6-9 · B2）的行为与接缝断言。
/// </summary>
public sealed class ModuleProfileSectionRegistryContractTests
{
    [Fact]
    public void Facade_And_Static_Share_SingleSourceOfTruth()
    {
        var facade = new ModuleProfileSectionRegistryService();

        // 门面登记 → 静态侧可见（converter 走的即静态侧）
        string viaFacade = "g6-9-facet-via-facade";
        facade.Register(viaFacade, typeof(FakeSection));
        Assert.True(ModuleProfileSectionRegistry.IsRegistered(viaFacade));
        Assert.Equal(typeof(FakeSection), facade.Resolve(viaFacade));

        // 静态登记 → 门面侧可见（同一 ConcurrentDictionary）
        string viaStatic = "g6-9-facet-via-static";
        ModuleProfileSectionRegistry.Register(viaStatic, typeof(FakeSection));
        Assert.True(facade.IsRegistered(viaStatic));
        Assert.Contains(viaStatic, facade.RegisteredModuleIds);
    }

    [Fact]
    public void Facade_CreateDefaultSection_DelegatesToStatic()
    {
        var facade = new ModuleProfileSectionRegistryService();
        string id = "g6-9-facet-default";
        facade.Register(id, typeof(FakeSection));

        IModuleProfileSection? section = facade.CreateDefaultSection(id);

        Assert.IsType<FakeSection>(section);
        Assert.Null(facade.CreateDefaultSection("g6-9-facet-never-registered"));
    }

    [Fact]
    public void ProfileManager_UsesInjectedRegistry_SeamIsHonored()
    {
        var fake = new FakeRegistry(register: ["known-module"]);
        ProfileManager manager = new(EmptyBaseDirOptions(), fake);

        TestProfile profile = manager.Create("known-module", "p1");

        Assert.NotNull(profile.ModuleSection);
        Assert.Equal("known-module", profile.ModuleSection!.ModuleId);

        // 未注册模块被注入的 fake 判定拒绝（证明判定走 fake 而非全局静态）
        Assert.Throws<InvalidOperationException>(() => manager.Create("not-in-fake", "p2"));
    }

    [Fact]
    public void AddProfileSystem_RegistersFacade_AsSingleton()
    {
        ServiceCollection services = [];
        services.AddProfileSystem();
        using ServiceProvider provider = services.BuildServiceProvider();

        IModuleProfileSectionRegistry? registry = provider.GetService<IModuleProfileSectionRegistry>();

        Assert.NotNull(registry);
        Assert.IsType<ModuleProfileSectionRegistryService>(registry);
        Assert.Same(registry, provider.GetService<IModuleProfileSectionRegistry>());
    }

    private static ProfileOptions EmptyBaseDirOptions() => new()
    {
        // 指向独立临时目录：ProfileManager 构造即 LoadAll（缺目录只新建），避免污染测试 bin
        BaseDirectory = Path.Combine(Path.GetTempPath(), "af-g69-test-" + Guid.NewGuid().ToString("N")),
    };

    /// <summary>最小档案段（仅满足判别器 ModuleId）。</summary>
    private sealed class FakeSection : IModuleProfileSection
    {
        public string ModuleId { get; set; } = string.Empty;
    }

    /// <summary>可编程注册表 fake：仅对指定 id 判为已注册并产默认段。</summary>
    private sealed class FakeRegistry : IModuleProfileSectionRegistry
    {
        private readonly HashSet<string> _registered;

        public FakeRegistry(IEnumerable<string> register) =>
            _registered = new HashSet<string>(register, StringComparer.OrdinalIgnoreCase);

        public void Register(string moduleId, Type sectionType) => _registered.Add(moduleId);
        public Type? Resolve(string? moduleId) =>
            IsRegistered(moduleId) ? typeof(FakeSection) : null;
        public bool IsRegistered(string? moduleId) =>
            !string.IsNullOrWhiteSpace(moduleId) && _registered.Contains(moduleId);
        public IModuleProfileSection? CreateDefaultSection(string? moduleId) =>
            IsRegistered(moduleId) ? new FakeSection { ModuleId = moduleId! } : null;
        public IReadOnlyCollection<string> RegisteredModuleIds => _registered.ToArray();
    }
}
