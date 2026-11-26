// ============================================================================
//  文件：StationAbstractionLayersTests.cs
//  说明：C4（G5-3）工位抽象两层收敛的结构护栏。
//        外部只保留两层契约——IStationOrchestrator（宿主侧）+ IStationRuntime（A3 拆分的聚合面）。
//        Station 实体（第三层）此前经三处对外契约泄露：
//          · IModuleUiContribution.CreateStationViewModel(Station, ...)   —— 模块面
//          · IStationOrchestrator.Stations : IReadOnlyList<Station>       —— 宿主面
//          · IStationViewModelFactory.Create(Station, ...)                —— UI 面（宿主工程，测试工程未引用，不在此反射）
//        收敛后：三处契约一律改用 IStationRuntime，Station 退出两层对外契约的签名面。
//        本用例以「按成员名反射」的方式断言形状，编译期不依赖新成员名，
//        改造前红、改造后绿（G1-7 纯反射、不触碰硬件/UI）。
// ============================================================================

using System.Reflection;
using AppFramework.Module;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Station;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// 断言两层对外契约（<see cref="IStationOrchestrator"/> / <see cref="ITestModuleDescriptor"/>）
/// 不再在任一成员签名中暴露 <see cref="Station"/> 实体，且宿主面以 <c>StationRuntimes</c>
/// （<see cref="IReadOnlyList{T}"/> of <see cref="IStationRuntime"/>）替代旧 <c>Stations</c>。
/// </summary>
public sealed class StationAbstractionLayersTests
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <summary>
    /// 枚举接口全部成员签名里出现的类型：属性类型、方法返回/参数类型、事件委托类型，
    /// 并展开一层泛型实参（捕获 <see cref="IReadOnlyList{T}"/> 里的 T）。
    /// 注意：接口的 <c>GetMembers()</c> 不会自动展平继承的基接口成员，故须显式遍历
    /// 「自身 + <see cref="Type.GetInterfaces()"/> 全部基面」并对每一面取 DeclaredOnly 成员，
    /// 否则聚合 marker（自身 0 成员）会漏检其继承面上泄露的类型（假绿）。
    /// </summary>
    private static IEnumerable<Type> ReferencedTypes(Type interfaceType)
    {
        foreach (Type facet in new[] { interfaceType }.Concat(interfaceType.GetInterfaces()))
        {
            foreach (PropertyInfo property in facet.GetProperties(Declared))
            {
                yield return property.PropertyType;
                foreach (Type argument in property.PropertyType.GetGenericArguments())
                {
                    yield return argument;
                }
            }

            foreach (MethodInfo method in facet.GetMethods(Declared).Where(method => !method.IsSpecialName))
            {
                yield return method.ReturnType;
                foreach (Type argument in method.ReturnType.GetGenericArguments())
                {
                    yield return argument;
                }

                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    yield return parameter.ParameterType;
                    foreach (Type argument in parameter.ParameterType.GetGenericArguments())
                    {
                        yield return argument;
                    }
                }
            }

            foreach (EventInfo eventInfo in facet.GetEvents(Declared))
            {
                yield return eventInfo.EventHandlerType!;
                foreach (Type argument in eventInfo.EventHandlerType!.GetGenericArguments())
                {
                    yield return argument;
                }
            }
        }
    }

    [Fact]
    public void StationOrchestrator_DoesNotExpose_StationEntity()
    {
        Assert.DoesNotContain(typeof(Station), ReferencedTypes(typeof(IStationOrchestrator)));
    }

    [Fact]
    public void StationOrchestrator_Exposes_StationRuntimes_Not_Stations()
    {
        // 旧宿主面 Stations（IReadOnlyList<Station>）应被移除；改由 StationRuntimes 暴露 IStationRuntime 列表。
        Assert.Null(typeof(IStationOrchestrator).GetProperty("Stations"));

        PropertyInfo? runtimes = typeof(IStationOrchestrator).GetProperty("StationRuntimes");
        Assert.NotNull(runtimes);
        Assert.Equal(typeof(IReadOnlyList<IStationRuntime>), runtimes!.PropertyType);
    }

    [Fact]
    public void ModuleUiContribution_CreateStationViewModel_DoesNotTake_StationEntity()
    {
        MethodInfo? create = typeof(IModuleUiContribution).GetMethod("CreateStationViewModel");
        Assert.NotNull(create);

        Type[] parameterTypes = create!.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
        Assert.DoesNotContain(typeof(Station), parameterTypes);
        Assert.Equal([typeof(IStationRuntime), typeof(IServiceProvider)], parameterTypes);
    }

    [Fact]
    public void ModuleDescriptorContract_DoesNotExpose_StationEntity()
    {
        // marker 聚合四面；展开后整个模块契约面都不得再引用 Station 实体。
        Assert.DoesNotContain(typeof(Station), ReferencedTypes(typeof(ITestModuleDescriptor)));
    }
}
