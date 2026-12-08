// ============================================================================
//  文件：IScanStepHost.cs
//  说明：扫码工步（清洗 → 档案规则 → 外部准入校验 → 成功/失败动作）的宿主契约。
//        状态基类只负责循环、超时与调度；工位差异全部落在宿主钩子里，
//        自定义扫码流程（如 RightWiper 的 Start=0 回退、自动扫码）无需改造状态机。
// ============================================================================

namespace AppFramework.Module.Integration;

/// <summary>扫码工步钩子的返回结果。</summary>
public enum ScanStepOutcome
{
    /// <summary>验证通过且后续动作已完成，退出扫码状态。</summary>
    Completed,

    /// <summary>验证通过但需留在扫码状态继续等待（如等 PLC 采集闸门期间来了新码）。</summary>
    Retry,

    /// <summary>验证通过但流程被中止（清空/重置等外部事件），退出扫码状态。</summary>
    Aborted,
}

/// <summary>
/// 扫码校验失败原因类型；模块状态机据此决定后续动作（如按类型写不同 PLC 寄存器值）。
/// </summary>
public enum ScanRejectKind
{
    /// <summary>本地码校验失败（档案序列号规则不匹配）。</summary>
    LocalRule,

    /// <summary>在线校验失败（含在线校验超时、不可达与未返回结果）。</summary>
    OnlineValidation,

    /// <summary>已达重测限制。</summary>
    RetestLimit,
}

/// <summary>扫码校验拒绝结果：原因文案 + 失败类型。</summary>
/// <param name="Reason">拒绝原因（可直接写入 ErrorMessage）</param>
/// <param name="Kind">失败类型</param>
public sealed record ScanRejection(string Reason, ScanRejectKind Kind);

/// <summary>
/// 扫码工步宿主：提供工位标识与校验参数，并承载成功/失败后的模块动作。
/// 状态基类 <see cref="ScanStepStateBase{THost}"/> 只调用本契约，不感知 PLC 或事件细节。
/// </summary>
public interface IScanStepHost
{
    /// <summary>工位号（提示文案与外部校验请求使用）。</summary>
    int StationNumber { get; }

    /// <summary>工位名称（日志与外部校验请求使用）。</summary>
    string StationName { get; }

    /// <summary>当前测试模块标识；由工步自动注入外部校验请求，模块不再手写。</summary>
    string? ModuleId { get; }

    /// <summary>扫码超时毫秒；0 = 不限时。</summary>
    int ScanTimeoutMs { get; }

    /// <summary>扫码状态驻留轮询间隔（毫秒）。</summary>
    int PollIntervalMs { get; }

    /// <summary>
    /// 外部准入校验；null = 该模块未声明校验端点（只做本地档案规则）。
    /// 端点选择由模块描述符的绑定声明决定，基类不猜测。
    /// </summary>
    IScanExternalValidation? ExternalValidation { get; }

    /// <summary>
    /// 重测限制闸口；null = 未接入（只做本地档案规则与在线校验）。
    /// 在本地码规则通过后、在线校验之前执行。
    /// </summary>
    IRetestLimitGate? RetestLimitGate => null;

    /// <summary>取走挂起条码（原子清空）；无码返回 null。</summary>
    string? TakePendingBarcode();

    /// <summary>写入/清空错误提示。</summary>
    void SetError(string? message);

    /// <summary>本地档案规则校验；null = 通过，返回文案 = 拒绝原因。</summary>
    string? ValidateProfileRule(string barcode);

    /// <summary>扫码超时的提示文案（各工位可保留既有语言键）。</summary>
    string FormatScanTimeoutMessage();

    /// <summary>校验通过后的动作：写 SN、写 PLC 标志、等闸门、触发事件。</summary>
    Task<ScanStepOutcome> OnScanVerifiedAsync(string barcode, CancellationToken cancellationToken);

    /// <summary>
    /// 拒绝/超时动作：清码、PLC 回退、写错误、触发事件。
    /// <paramref name="isTimeout"/> = true 时表示等待扫码超时而非校验拒绝，此时 <paramref name="kind"/> 为 null。
    /// </summary>
    Task OnScanRejectedAsync(string reason, ScanRejectKind? kind, bool isTimeout, CancellationToken cancellationToken);
}
