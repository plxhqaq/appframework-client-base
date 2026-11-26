using AppFramework.Core.Licensing;

namespace AppFramework.Client.Tests.Licensing;

/// <summary>
/// 启动授权门禁的 fail-closed 契约（<see cref="LicenseAccessGate"/>）。
/// <para>
/// 现场 bug 口径：判定主体内部抛异常时 <c>LicenseService.RefreshCoreAsync</c> 按“保持上一次判定”返回，
/// 而进程初始态是 <c>LicenseState.Unknown</c>（表面 <c>Unmanaged</c>、<c>CanRun = true</c>）。
/// 只按“能不能跑”判门禁时，**让校验失败就成了免授权通道**；因此判定结果必须额外带
/// “确实判过”的标记（<c>LicenseState.Evaluated</c>），两者都满足才放行。
/// </para>
/// <para>
/// 这里只锁纯判定口径；WPF 侧（<c>App.OnStartup</c> 的激活窗分支）与 <c>LicenseState.Unknown</c> 的
/// <c>Evaluated = false</c> 均由编译期 <c>#if LICENSE_GUARD</c> 收口，测试工程不引用该 WPF 工程。
/// </para>
/// </summary>
public sealed class LicenseStateGateTests
{
    [Fact]
    public void UnknownNotEvaluated_BlocksStartup()
    {
        // 初始态：Unmanaged + Evaluated=false（判定还没跑完）→ 必须先判定，不得直接放行
        Assert.True(LicenseAccessGate.RequiresActivation(canRun: true, evaluated: false));
    }

    [Fact]
    public void UnmanagedEvaluated_PassesStartup()
    {
        // 判定跑完且结论是“不限制”（服务端未启用授权管理 / 本构建无公钥）→ 照旧不拦
        Assert.False(LicenseAccessGate.RequiresActivation(canRun: true, evaluated: true));
    }

    [Fact]
    public void LockedBlocksRegardlessOfEvaluation()
    {
        Assert.True(LicenseAccessGate.RequiresActivation(canRun: false, evaluated: true));
        Assert.True(LicenseAccessGate.RequiresActivation(canRun: false, evaluated: false));
    }

    [Fact]
    public void EvaluatedFlag_IsTheOnlyDifferenceBetweenInitialStateAndUnmanagedVerdict()
    {
        // 两者 Status 都是 Unmanaged（CanRun=true），只有 Evaluated 不同——门禁必须能区分它们，
        // 否则“让判定抛异常”与“服务端真的没启用授权”在启动路径上不可分辨。
        Assert.False(LicenseAccessGate.RequiresActivation(canRun: true, evaluated: true));
        Assert.True(LicenseAccessGate.RequiresActivation(canRun: true, evaluated: false));
    }
}
