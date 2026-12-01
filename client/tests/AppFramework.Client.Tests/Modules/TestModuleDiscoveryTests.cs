// ============================================================================
//  文件：TestModuleDiscoveryTests.cs
//  说明：G6-11（B3）模块清单扫描装配核心的本地单测（先红后绿，G1-7）。
//        锁定三条行为不变量：
//          ① 过滤——只装配「带 [TestModule] + 实现 ITestModuleDescriptor + 具体类 + 有参数化构造函数」的类型；
//             抽象基类、未标记类、非描述符类型一律排除；
//          ② 排序——按 (Order 升序 → ModuleId 忽略大小写 → 类型名) 稳定升序，杜绝反射/程序集顺序漂移；
//          ③ 命名筛——SelectModuleAssemblyNames 只保留 AppFramework.Module.*.UI，
//             排除其它 *.UI（如 AppFramework.Hardware.*.UI）与非 UI 抽象层。
//        合成 stub 验证过滤与排序机制；真实 full 分支模块扫描断言同时覆盖新增电阻描述符契约。
// ============================================================================

using System.Reflection;
using AppFramework.Data.Processing.Models;
using AppFramework.Extensions;
using AppFramework.Module;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Modules;

/// <summary>
/// <see cref="TestModuleDiscovery"/> 扫描装配核心（G6-11）的行为断言。
/// </summary>
public sealed class TestModuleDiscoveryTests
{
#if BRANCH_FULL
    [Fact]
    public void Discover_RealFullBranchModules_IncludesEveryDescriptor()
    {
        IReadOnlyList<ITestModuleDescriptor> result = TestModules.All;

        Assert.Equal(
            ["TorqueTest", "VirtualPosition", "HipotTest", "InternalResistance",
             "InsulationResistance", "Capacitance", "EcgResistance", "RightWiperMotor", "RightWiperVision", "ServoPress"],
            result.Select(d => d.ModuleId));
        Assert.All(result, descriptor => Assert.Equal(typeof(object), descriptor.GetType().BaseType));
    }
#endif

    [Fact]
    public void DiscoverFromTypes_KeepsOnlyAttributedDescriptors_OrderedByOrder()
    {
        Type[] candidates =
        [
            typeof(BravoStub),
            typeof(AlphaStub),
            typeof(NotAttributedStub),
            typeof(string),
        ];

        IReadOnlyList<ITestModuleDescriptor> result = TestModuleDiscovery.DiscoverFromTypes(candidates);

        // 排除未标记（Ghost）与非描述符（string）；按 Order 1→2 得 Alpha、Bravo
        Assert.Equal(["Alpha", "Bravo"], result.Select(d => d.ModuleId));
    }

    [Fact]
    public void DiscoverFromTypes_SameOrder_TieBreakByModuleId()
    {
        Type[] candidates = [typeof(ZuluStub), typeof(EchoStub)];

        IReadOnlyList<ITestModuleDescriptor> result = TestModuleDiscovery.DiscoverFromTypes(candidates);

        // 同为 Order=5：按 ModuleId 升序，Echo 先于 Zulu
        Assert.Equal(["Echo", "Zulu"], result.Select(d => d.ModuleId));
    }

    [Fact]
    public void DiscoverFromTypes_ExcludesAbstractDescriptorBase()
    {
        IReadOnlyList<ITestModuleDescriptor> result =
            TestModuleDiscovery.DiscoverFromTypes([typeof(DescriptorStub)]);

        Assert.Empty(result);
    }

    [Fact]
    public void Discover_OverAssembly_FindsAllAttributedStubsInOrder()
    {
        IReadOnlyList<ITestModuleDescriptor> result =
            TestModuleDiscovery.Discover(typeof(TestModuleDiscoveryTests).Assembly);

        // 本测试程序集内带标记的 stub：Alpha(1)、Bravo(2)、Echo(5)、Zulu(5)
        Assert.Equal(["Alpha", "Bravo", "Echo", "Zulu"], result.Select(d => d.ModuleId));
    }

    [Fact]
    public void SelectModuleAssemblyNames_KeepsOnlyModuleUiConvention()
    {
        AssemblyName[] referenced =
        [
            new("AppFramework.Module.TorqueTest.UI"),
            new("AppFramework.Module.VirtualPosition.UI"),
            new("AppFramework.Hardware.Scan.UI"),   // 前缀非 Module → 排除
            new("AppFramework.Module"),              // 无 .UI 后缀 → 排除
            new("AppFramework.Service.Login"),       // 完全不符 → 排除
        ];

        IReadOnlyList<AssemblyName> result = TestModuleDiscovery.SelectModuleAssemblyNames(referenced);

        Assert.Equal(
            ["AppFramework.Module.TorqueTest.UI", "AppFramework.Module.VirtualPosition.UI"],
            result.Select(n => n.Name));
    }

    // ===== 合成 stub：验证扫描核心，不参与真实装配 =====

    /// <summary>描述符空实现基类（抽象：本身不应被发现）。</summary>
    private abstract class DescriptorStub : ITestModuleDescriptor
    {
        public abstract string ModuleId { get; }
        public string DisplayNameKey => "STUB";
        public ModuleCapabilities Capabilities => new();
        public Type ProfileSectionType => typeof(object);
        public Type? StationViewModelType => null;
        public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services) => null;
        public IReadOnlyList<ModulePageDescriptor> Pages => [];
        public ProfileSectionEditorDescriptor? ProfileSectionEditor => null;
        public Uri? ResourceDictionaryUri => null;
        public IStationRuntime CreateStationRuntime(StationRuntimeRequest request) => throw new NotSupportedException();
        public IReadOnlyList<DataSourceDescriptor> DataSources => [];
        public ProcessingGraphDefinition CreateDefaultGraph() => null!;
        public IEnumerable<ServiceDescriptor> ContributeServices() => [];
    }

    [TestModule("Alpha", Order = 1)]
    private sealed class AlphaStub : DescriptorStub
    {
        public override string ModuleId => "Alpha";
    }

    [TestModule("Bravo", Order = 2)]
    private sealed class BravoStub : DescriptorStub
    {
        public override string ModuleId => "Bravo";
    }

    [TestModule("Echo", Order = 5)]
    private sealed class EchoStub : DescriptorStub
    {
        public override string ModuleId => "Echo";
    }

    [TestModule("Zulu", Order = 5)]
    private sealed class ZuluStub : DescriptorStub
    {
        public override string ModuleId => "Zulu";
    }

    /// <summary>未标记 [TestModule]：即便实现契约也应被过滤（R1：Template 描述符即靠此机制被排除）。</summary>
    private sealed class NotAttributedStub : DescriptorStub
    {
        public override string ModuleId => "Ghost";
    }
}
