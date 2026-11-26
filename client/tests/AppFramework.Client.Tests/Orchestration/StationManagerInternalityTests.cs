// ============================================================================
//  文件：StationManagerInternalityTests.cs
//  说明：C4（G5-3）配套护栏——具体类 StationManager 降级为实现细节（internal），
//        不再出现在 Core 公共 API 中。IStationManager 接口与 Station 实体在 Option A
//        下仍保留 public（基础设施 HistoryCleanupService / 编排层内部装配使用），
//        但已不被两层对外契约引用（见 StationAbstractionLayersTests）。
//        以「按类型名反射」定位具体类，避免测试工程对 internal 类型的编译期依赖：
//        改造前 StationManager 为 public → 红；改造后为 internal → 绿（G1-7）。
// ============================================================================

using AppFramework.Service.Station;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// 断言具体类 <c>StationManager</c> 已从公共 API 收敛为 internal，同时仍实现 <see cref="IStationManager"/>
/// （确保是「降级可见性」而非「删除/改名」）。
/// </summary>
public sealed class StationManagerInternalityTests
{
    [Fact]
    public void StationManager_IsInternal_ButStillImplementsInterface()
    {
        Type? manager = typeof(IStationManager).Assembly
            .GetType("AppFramework.Service.Station.StationManager", throwOnError: false);

        Assert.NotNull(manager);
        Assert.False(manager!.IsPublic, "StationManager 应为 internal（不再出现在 Core 公共 API）");
        Assert.True(typeof(IStationManager).IsAssignableFrom(manager), "StationManager 仍须实现 IStationManager");
    }
}
