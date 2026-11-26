// ============================================================================
//  文件：IModuleServiceRegistrarContractTests.cs
//  说明：G6-7（A2）契约护栏——DI 注册从"把活的 IServiceCollection 交给模块"的
//        命令式，改为"模块返回 ServiceDescriptor 清单、宿主转写"的声明式。
//        本用例锁死这一退化红线（防止有人再把容器/ServiceProvider 直接塞回契约面）：
//          ① 五面（Identity/UiContribution/RuntimeFactory/ServiceRegistrar/PersistenceContribution）的
//             任意方法参数里都不得出现 IServiceCollection（模块不再直接操作容器）；
//          ② 服务贡献面两个方法必须返回 IEnumerable<ServiceDescriptor>（声明式清单）；
//          ③ marker 只聚合五面、服务贡献面成员互斥（与 Surface 用例互补，聚焦注册面）。
//        纯反射、不触碰硬件/UI，属本地确定性单测（G1-7）。
// ============================================================================

using System.Reflection;
using AppFramework.Module;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Modules;

/// <summary>
/// <see cref="IModuleServiceRegistrar"/> 声明式契约（G6-7 · A2）的结构断言。
/// </summary>
public sealed class IModuleServiceRegistrarContractTests
{
    private static readonly Type[] Facets =
    [
        typeof(IModuleIdentity),
        typeof(IModuleUiContribution),
        typeof(IModuleRuntimeFactory),
        typeof(IModuleServiceRegistrar),
        typeof(IModulePersistenceContributionProvider),
    ];

    // 只取接口自身声明的方法（DeclaredOnly），marker 继承不把别面混入。
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static IEnumerable<MethodInfo> MethodsOf(Type interfaceType) =>
        interfaceType.GetMethods(Declared);

    [Fact]
    public void NoFacet_ExposesIServiceCollectionParameter()
    {
        // 红线：任何契约面的方法都不得接收 IServiceCollection（模块不再拿到活容器）。
        foreach (Type facet in Facets)
        {
            foreach (MethodInfo method in MethodsOf(facet))
            {
                foreach (ParameterInfo param in method.GetParameters())
                {
                    Assert.False(
                        typeof(IServiceCollection).IsAssignableFrom(param.ParameterType),
                        $"契约面 {facet.Name}.{method.Name} 的参数 {param.Name} 暴露了 IServiceCollection：应改为声明式返回 ServiceDescriptor 清单");
                }
            }
        }
    }

    [Fact]
    public void ContributeServices_ReturnsServiceDescriptorList()
    {
        MethodInfo contribute = MethodsOf(typeof(IModuleServiceRegistrar))
            .Single(m => m.Name == nameof(IModuleServiceRegistrar.ContributeServices));

        Assert.Equal(
            typeof(IEnumerable<ServiceDescriptor>),
            contribute.ReturnType);
        Assert.Empty(contribute.GetParameters());
    }

    [Fact]
    public void ContributeStationServices_ReturnsServiceDescriptorList_TakingRequest()
    {
        MethodInfo contribute = MethodsOf(typeof(IModuleServiceRegistrar))
            .Single(m => m.Name == nameof(IModuleServiceRegistrar.ContributeStationServices));

        Assert.Equal(
            typeof(IEnumerable<ServiceDescriptor>),
            contribute.ReturnType);

        ParameterInfo[] parameters = contribute.GetParameters();
        Assert.Single(parameters);
        Assert.Equal(typeof(StationRuntimeRequest), parameters[0].ParameterType);
    }

    [Fact]
    public void Marker_AggregatesRegistrarFacet_WithNoOwnRegistrationMembers()
    {
        // marker 只做聚合：服务贡献成员来自 IModuleServiceRegistrar，marker 自身不重复声明。
        Type[] inherited = typeof(ITestModuleDescriptor).GetInterfaces();
        Assert.Contains(typeof(IModuleServiceRegistrar), inherited);

        Assert.Empty(MethodsOf(typeof(ITestModuleDescriptor)));
        Assert.Empty(typeof(ITestModuleDescriptor).GetProperties(Declared));
    }
}
