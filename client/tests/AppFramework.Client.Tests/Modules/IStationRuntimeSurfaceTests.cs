// ============================================================================
//  文件：IStationRuntimeSurfaceTests.cs
//  说明：G6-10 契约分层的结构护栏（阶段 A 里程碑）。
//        把原 34+ 成员的巨型接口 IStationRuntime 按「谁消费」拆为 7 个职责面 + marker 聚合后，
//        本用例锁定契约面的形状，防止后续重构"顺手把成员加回 marker / 面归属放错 /
//        两面重复声明"这类退化：
//          ① marker 只聚合七面、自身不声明任何成员（向后兼容靠接口继承自动满足，
//             实现者各模块 Context 与消费者编排/扫码路由/共享主页均零改动）；
//          ② 七面各自成员集合精确匹配（多一个/少一个都红）；
//          ③ 七面成员两两互斥（同一成员不得同时出现在两面），且并集恰为 marker 全部能力；
//          ④ marker 可被逐面收窄（任一 IStationRuntime 实例均可按角色当某一面用）。
//        纯反射、不触碰硬件/UI，属本地确定性单测（G1-7）。
//  备注：IStationScanRouting 的抢占领取回调已经 A3b 显式接口化（IPreemptiveClaimSource +
//        AttachPreemptiveClaimSource 挂载方法），不再暴露公开可写委托属性；本护栏锁定这一形状。
// ============================================================================

using System.Reflection;
using AppFramework.Module;

namespace AppFramework.Client.Tests.Modules;

/// <summary>
/// <see cref="IStationRuntime"/> 七面分层（<see cref="IStationIdentity"/> /
/// <see cref="IStationProfile"/> / <see cref="IStationLifecycle"/> / <see cref="IStationCommand"/> /
/// <see cref="IStationScanRouting"/> / <see cref="IStationPresentation"/> / <see cref="IStationHardware"/>）的结构断言。
/// </summary>
public sealed class IStationRuntimeSurfaceTests
{
    // 只取接口自身声明的成员（DeclaredOnly），避免 marker 继承把七面混入单面统计。
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static readonly Type[] Facets =
    [
        typeof(IStationIdentity),
        typeof(IStationProfile),
        typeof(IStationLifecycle),
        typeof(IStationCommand),
        typeof(IStationScanRouting),
        typeof(IStationPresentation),
        typeof(IStationHardware),
    ];

    private static SortedSet<string> MemberNames(Type interfaceType)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (PropertyInfo p in interfaceType.GetProperties(Declared))
        {
            names.Add(p.Name);
        }
        foreach (MethodInfo m in interfaceType.GetMethods(Declared))
        {
            // 过滤属性/事件访问器（get_XXX / set_XXX / add_XXX / remove_XXX）等合成方法，只留真实方法名。
            if (!m.IsSpecialName)
            {
                names.Add(m.Name);
            }
        }
        foreach (EventInfo e in interfaceType.GetEvents(Declared))
        {
            names.Add(e.Name);
        }
        return new SortedSet<string>(names, StringComparer.Ordinal);
    }

    [Fact]
    public void Marker_InheritsExactly_SevenFacets()
    {
        Type[] inherited = typeof(IStationRuntime).GetInterfaces();

        foreach (Type facet in Facets)
        {
            Assert.Contains(facet, inherited);
        }
        Assert.Equal(7, inherited.Length);
    }

    [Fact]
    public void Marker_DeclaresNoOwnMembers()
    {
        // marker 只做聚合：任何"顺手把成员加回 IStationRuntime"都应在此红。
        Assert.Empty(typeof(IStationRuntime).GetProperties(Declared));
        Assert.Empty(typeof(IStationRuntime).GetMethods(Declared));
        Assert.Empty(typeof(IStationRuntime).GetEvents(Declared));
    }

    [Fact]
    public void Facet_Identity_HasExactMembers()
    {
        Assert.Equal(
            new[] { "ModuleId", "StationName", "StationNumber" },
            MemberNames(typeof(IStationIdentity)));
    }

    [Fact]
    public void Facet_Profile_HasExactMembers()
    {
        Assert.Equal(
            new[] { "ModuleProfileSection", "Profile", "ProfileName" },
            MemberNames(typeof(IStationProfile)));
    }

    [Fact]
    public void Facet_Lifecycle_HasExactMembers()
    {
        Assert.Equal(
            new[] { "GetPhase", "IsIdle", "IsTesting", "OnStationStartedAsync", "PollIdleAsync", "StateMachine" },
            MemberNames(typeof(IStationLifecycle)));
    }

    [Fact]
    public void Facet_Command_HasExactMembers()
    {
        Assert.Equal(
            new[] { "ClearSerialNumberAndResetAsync", "SetPendingBarcode", "StartFromIdleAsync", "SubmitSerialNumberAsync" },
            MemberNames(typeof(IStationCommand)));
    }

    [Fact]
    public void Facet_ScanRouting_HasExactMembers()
    {
        Assert.Equal(
            new[]
            {
                "AttachPreemptiveClaimSource",
                "ClearPreemptiveScanAsync",
                "IsScanAwaitingState",
                "NotifyScanCheckTimeoutAsync",
                "ScanTimeoutMs",
                "SignalPreemptiveScanAsync",
            },
            MemberNames(typeof(IStationScanRouting)));
    }

    [Fact]
    public void Facet_ScanRouting_HasNoWritableDelegateProperty()
    {
        // G6-10 / A3b 不变量：抢占领取回调不再以公开可写委托属性暴露（已改 IPreemptiveClaimSource + Attach 方法）。
        foreach (PropertyInfo p in typeof(IStationScanRouting).GetProperties(Declared))
        {
            Assert.False(
                typeof(Delegate).IsAssignableFrom(p.PropertyType),
                $"{p.Name} 仍为委托类型属性，应改为显式接口承载");
        }
        // 正向：领取回调的注入接缝存在且为方法（非属性）。
        Assert.Contains("AttachPreemptiveClaimSource", MemberNames(typeof(IStationScanRouting)));
    }

    [Fact]
    public void Facet_Presentation_HasExactMembers()
    {
        Assert.Equal(
            new[]
            {
                "CurrentResult",
                "CurrentStateDisplayName",
                "ErrorReported",
                "GetLiveCurves",
                "HandlesResultPersistence",
                "ResultUpdated",
                "SerialNumberChanged",
                "StationCode",
                "TestFinishedAt",
                "TestStartedAt",
                "UsesInAppErrorNotification",
            },
            MemberNames(typeof(IStationPresentation)));
    }

    [Fact]
    public void Facet_Hardware_HasExactMembers()
    {
        Assert.Equal(
            new[] { "PlcClient", "PushRunParametersAsync", "RebindCollector", "RebindPlc" },
            MemberNames(typeof(IStationHardware)));
    }

    [Fact]
    public void Facets_AreMutuallyDisjoint()
    {
        // 同一成员不得同时出现在两面：逐对比对交集为空。
        for (int i = 0; i < Facets.Length; i++)
        {
            for (int j = i + 1; j < Facets.Length; j++)
            {
                SortedSet<string> left = MemberNames(Facets[i]);
                SortedSet<string> right = MemberNames(Facets[j]);
                Assert.Empty(left.Intersect(right));
            }
        }
    }

    [Fact]
    public void FacetUnion_CoversAllMarkerMembers_NoMoreNoLess()
    {
        // 七面并集 = marker 全部能力，且总数锁定 37（防止成员被漏归或凭空新增）。
        var union = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Type facet in Facets)
        {
            union.UnionWith(MemberNames(facet));
        }

        Assert.Equal(37, union.Count);
    }

    [Fact]
    public void Marker_CanBeNarrowedToEachFacet()
    {
        // 消费者收窄前提：任一 IStationRuntime 均可按角色当某一面用（接口继承保证）。
        foreach (Type facet in Facets)
        {
            Assert.True(
                facet.IsAssignableFrom(typeof(IStationRuntime)),
                $"IStationRuntime 应可收窄为 {facet.Name}");
        }
    }
}
