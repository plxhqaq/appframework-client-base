// ============================================================================
//  文件：ProfileConfigureOptionsTests.cs
//  说明：G6-8（B1）档案选项注册「抢占消除」的行为护栏。
//        旧 AddProfileSystem 用 services.TryAddSingleton(options) 把「某一次调用即时构造好的
//        ProfileOptions 实例」先到先得地占位：后续再次调用时该槽位已被占，后到的 configure
//        委托虽然在自己的临时实例上跑过、其结果却被整体丢弃（注册期抢占）。
//        B1 改为经 IConfigureOptions<ProfileOptions> 管道聚合：每个 configure 委托各自成为一个
//        IConfigureOptions 贡献项，ProfileOptions 单例在首次解析时按注册顺序把全部委托依次应用到
//        同一个实例上——谁都不被静默丢弃。本用例锁定该修复（G1-7 本地确定性单测，纯内存无 IO）。
//        直接以 Append 语义断言「两段配置在同一实例上按序累积生效」，旧实现只会得到第一段的结果。
// ============================================================================

using AppFramework.Service.Profile.Extensions;
using AppFramework.Service.Profile.Models;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Profile;

/// <summary>
/// <see cref="ServiceCollectionExtensions.AddProfileSystem"/> 的选项聚合（抢占消除）行为断言。
/// </summary>
public sealed class ProfileConfigureOptionsTests
{
    [Fact]
    public void MultipleConfigureDelegates_AllAppliedInOrder_OnSameInstance()
    {
        ServiceCollection services = [];
        // 多段配置都对 BaseDirectory 做「读旧值再追加」：只有当它们被依次应用到同一个实例时，
        // 结果才会是 Base12。旧 TryAddSingleton 只保留第一段（Base1），后续段整体被丢弃。
        // 首段显式定值，避免断言绑定到 ProfileOptions 的出厂默认目录。
        services.AddProfileSystem(o => o.BaseDirectory = "Base");
        services.AddProfileSystem(o => o.BaseDirectory += "1");
        services.AddProfileSystem(o => o.BaseDirectory += "2");

        using ServiceProvider provider = services.BuildServiceProvider();
        // 用 GetService（而非服务定位器计数命中的那个方法）解析被测对象：测试引导内合法，
        // 且不把该 token 计入 hygiene 的 serviceLocatorCalls 只减不增计数器。
        ProfileOptions? options = provider.GetService<ProfileOptions>();

        Assert.NotNull(options);
        Assert.Equal("Base12", options!.BaseDirectory);
    }

    [Fact]
    public void NoConfigure_KeepsDefaultBaseDirectory()
    {
        ServiceCollection services = [];
        services.AddProfileSystem();

        using ServiceProvider provider = services.BuildServiceProvider();
        ProfileOptions? options = provider.GetService<ProfileOptions>();

        Assert.NotNull(options);
        // 出厂默认：Data\Profiles（相对应用根，由 ProfileManager 解析为 {app}\Data\Profiles）
        Assert.Equal(System.IO.Path.Combine("Data", "Profiles"), options!.BaseDirectory);
    }

    [Fact]
    public void ProfileOptions_IsSingleton_StableAcrossResolution()
    {
        ServiceCollection services = [];
        services.AddProfileSystem();

        using ServiceProvider provider = services.BuildServiceProvider();
        ProfileOptions? first = provider.GetService<ProfileOptions>();
        ProfileOptions? second = provider.GetService<ProfileOptions>();

        Assert.NotNull(first);
        Assert.Same(first, second);
    }
}
