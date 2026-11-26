using AppFramework.Orchestration.Stations;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// 工位「测试类型（模块归属）」变更需重启的判定护栏：<see cref="StationOrchestrator"/> 的纯比较逻辑
/// <c>HasStationModuleChanged</c>（internal，经 InternalsVisibleTo 对本 .Tests 工程开放）。
///
/// 为什么值得测（缺陷复现，G1-7）：保存硬件设置时走热重绑，原先只把「数量/名称集合/采集器类型」变更
/// 判为需重启，唯独漏判 ModuleId 变更——运行时/状态机/设备调试卡片均按原模块装配，改测试类型既不即时生效、
/// 又不提示重启（用户现场：调整测试类型后设备调试页无反应也无重启提示）。本用例锁定「测试类型变更 → 判定需重启」，
/// 防止该结构变更再次被静默放行。纯比较、不触碰硬件/运行时，故入本地确定性单测。
/// </summary>
public sealed class StationModuleChangeTests
{
    private static bool Changed(
        IEnumerable<(string StationName, string ModuleId)> desired,
        IReadOnlyDictionary<string, string> current)
        => StationOrchestrator.HasStationModuleChanged(desired, name => current.GetValueOrDefault(name));

    [Fact]
    public void NoStationModuleChanged_ReturnsFalse()
    {
        var current = new Dictionary<string, string>
        {
            ["Station1"] = "TorqueTest",
            ["Station2"] = "VirtualPosition",
        };
        var desired = new[]
        {
            ("Station1", "TorqueTest"),
            ("Station2", "VirtualPosition"),
        };

        Assert.False(Changed(desired, current));
    }

    [Fact]
    public void AnyStationModuleChanged_ReturnsTrue()
    {
        var current = new Dictionary<string, string>
        {
            ["Station1"] = "TorqueTest",
            ["Station2"] = "VirtualPosition",
        };
        // 仅第二个工位切换了测试类型：整体应判为需重启
        var desired = new[]
        {
            ("Station1", "TorqueTest"),
            ("Station2", "TorqueTest"),
        };

        Assert.True(Changed(desired, current));
    }

    [Fact]
    public void EmptyDesired_ReturnsFalse()
    {
        var current = new Dictionary<string, string> { ["Station1"] = "TorqueTest" };

        Assert.False(Changed([], current));
    }

    [Fact]
    public void StationNotCurrentlyBound_IsNotFlaggedHere()
    {
        // 未绑定工位取到 null：交由上游「数量/名称集合变更」更早的重启分支处理，本判定不重复拦截。
        var current = new Dictionary<string, string> { ["Station1"] = "TorqueTest" };
        var desired = new[] { ("StationNew", "VirtualPosition") };

        Assert.False(Changed(desired, current));
    }

    [Fact]
    public void ModuleIdComparedOrdinal_CaseSensitive()
    {
        // 大小写敏感（Ordinal）：ModuleId 应在调用点经注册表 ResolveOrDefault 归一为规范值后再比较，
        // 此处固化「非规范相等即视为变更」的语义，防止把大小写漂移误判为未变更。
        var current = new Dictionary<string, string> { ["Station1"] = "TorqueTest" };
        var desired = new[] { ("Station1", "torqueTest") };

        Assert.True(Changed(desired, current));
    }
}
