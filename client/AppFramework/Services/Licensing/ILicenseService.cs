namespace AppFramework.Services.Licensing;

/// <summary>
/// 软件授权业务服务（状态机的唯一持有者）：在线拉取签名快照、离线授权码验签、时间锚点推算、合并判定。
/// <para>
/// 安全边界：本接口**不提供**任何“关闭授权/延长到期”的能力。运行期唯一的关闭方式是编译期裁剪
/// （<c>LicenseGuard=false</c>）或服务端 <c>License:Enabled=false</c>（返回 Unmanaged），
/// 避免现场自行绕过管控。
/// </para>
/// </summary>
public interface ILicenseService
{
    /// <summary>最近一次判定结果（未校验过时为 <see cref="LicenseState.Unknown"/>，不拦截）。</summary>
    LicenseState State { get; }

    /// <summary>判定结果变化流（含初始值）；订阅方自行编组回 UI 线程。</summary>
    IObservable<LicenseState> ObserveState();

    /// <summary>本机机器码（离线授权码绑定依据，也是报给供应商的那串码）。</summary>
    string DeviceCode { get; }

    /// <summary>
    /// 重新判定一次：先在线查询（内部 5 秒超时），失败则回退到缓存快照/离线授权码 + 时间锚点推算。
    /// 任何异常都在内部消化为“按离线处理”，不向调用方抛（启动路径不能被授权校验打断）。
    /// </summary>
    Task<LicenseState> RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 只用本地信息（缓存快照 / 离线授权码 / 时间锚点）判定一次，<b>不发起网络请求</b>。
    /// 供启动路径使用：在线查询本身有 5 秒超时，不能拿来拖慢开机；在线事实由后台监控首轮补上。
    /// </summary>
    Task<LicenseState> EvaluateLocalAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 录入离线授权码（粘贴文本或扫码枪输入）：验签 → 校验机器码 → 校验时限 → 持久化 → 立即重算状态。
    /// </summary>
    Task<LicenseApplyResult> ApplyOfflineCodeAsync(string? code, CancellationToken cancellationToken = default);

    /// <summary>从 <c>.lic</c> 文件导入离线授权码（内容为整串码，允许带换行/分隔符）。</summary>
    Task<LicenseApplyResult> ImportOfflineCodeFileAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// 标记“今天已提示过到期/未授权”：返回 true 表示今天第一次提示（调用方据此决定是否弹窗），
    /// false 表示今天已经提示过。用于避免每 6 小时的复检反复打扰。
    /// </summary>
    Task<bool> TryMarkDailyNoticeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 离线授权码录入结果。<see cref="Message"/> 已本地化，可直接展示。
/// </summary>
public sealed record LicenseApplyResult(bool Success, LicenseState State, string? Message)
{
    public static LicenseApplyResult Fail(LicenseState state, string message) => new(false, state, message);
}
