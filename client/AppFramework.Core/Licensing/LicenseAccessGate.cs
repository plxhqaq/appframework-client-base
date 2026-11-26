namespace AppFramework.Core.Licensing;

/// <summary>
/// 启动授权门禁的判定口径（fail-closed）：**判定“没跑完”与判定“为拦截”同样不放行**。
/// <para>
/// 背景：授权判定主体（<c>LicenseService.RefreshCoreAsync</c>）出内部异常时按“保持上一次判定”返回，
/// 而进程初始态是 <c>Unknown</c>（表面为 <c>Unmanaged</c>、可运行）。若门禁只看“能不能跑”，
/// “让校验抛异常”就等于一条免授权通道。因此判定结果必须额外携带一个“确实判过”的标记
/// （<c>LicenseState.Evaluated</c>），门禁两者都要满足。
/// </para>
/// <para>
/// 正常放行的两类：① 判定为可运行（Active/ExpiringSoon/GracePeriod）；② 判定为不限制
/// （服务端未启用授权管理，或本构建未内置公钥）。两者都必须带 <c>Evaluated = true</c>。
/// </para>
/// </summary>
public static class LicenseAccessGate
{
    /// <summary>是否需要弹激活窗/终止启动（<paramref name="evaluated"/> 为 false 时一律视为未通过）。</summary>
    public static bool RequiresActivation(bool canRun, bool evaluated) => !canRun || !evaluated;
}
