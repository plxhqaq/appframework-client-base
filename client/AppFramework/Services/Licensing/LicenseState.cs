using AppFramework.Server.Shared.Contracts;

namespace AppFramework.Services.Licensing;

/// <summary>
/// 客户端授权判定结果（授权状态机的唯一出口，UI 只读）。
/// <para>
/// 与 <see cref="LicenseStatusKind"/> 的区别：后者是服务端下发的**事实态**（Active/Revoked/…），
/// 不含“宽限还剩几天”“是否即将到期”这类本地换算；前者是客户端结合本地时间与配置算出的**最终判定**。
/// </para>
/// </summary>
public enum LicenseGuardStatus
{
    /// <summary>授权有效且不在即将到期区间内：正常。</summary>
    Active = 0,

    /// <summary>剩余天数不大于 <c>ExpiringSoonDays</c>：启动提示 + 常驻卡片，但正常可用。</summary>
    ExpiringSoon = 1,

    /// <summary>已过期但仍在宽限期内：每次启动提示“已过期，剩余宽限 N 天”，仍可用。</summary>
    GracePeriod = 2,

    /// <summary>宽限期满 / 已吊销 / 已暂停 / 时钟回拨 / 从未授权：拦截启动。</summary>
    Locked = 3,

    /// <summary>服务端未启用授权管理，或本客户端未内置公钥：**不限制**。</summary>
    Unmanaged = 5,
}

/// <summary>当前生效的授权来源（设置页需区分显示“在线授权”与“离线授权码”）。</summary>
public enum LicenseOrigin
{
    /// <summary>没有任何授权来源。</summary>
    None = 0,

    /// <summary>服务端下发的签名快照（含试用）。</summary>
    Online = 1,

    /// <summary>离线授权码（供应商按机器码签发）。</summary>
    OfflineCode = 2,
}

/// <summary>
/// 授权状态快照（不可变）。每次刷新产生一个新实例并推送给订阅方，
/// 订阅方在 <c>OnNext</c> 内自行编组回 UI 线程（与 <c>ServerGateway</c> 的状态流同一约定）。
/// </summary>
/// <param name="Status">最终判定。</param>
/// <param name="Origin">生效来源。</param>
/// <param name="Kind">授权类型（试用/正式）。</param>
/// <param name="NotAfter">到期时间（判定所依据的来源自带的到期日）。</param>
/// <param name="GraceDays">宽限天数（来源自带，客户端不可改）。</param>
/// <param name="RemainingDays">
/// 剩余天数：<see cref="LicenseGuardStatus.Active"/>/<see cref="LicenseGuardStatus.ExpiringSoon"/> 为距到期天数；
/// <see cref="LicenseGuardStatus.GracePeriod"/> 为剩余宽限天数；其余为 0。
/// </param>
/// <param name="DeviceCode">本机机器码（报给供应商、与离线码绑定的那串码）。</param>
/// <param name="LicenseNo">授权编号（在线快照与新版离线码都带）。</param>
/// <param name="Message">给用户看的原因/提示（已本地化）。</param>
/// <param name="EvaluatedAtUtc">本次判定所用的“当前时间”（在线时取服务端时间，离线时为锚点推算值）。</param>
/// <param name="ClockTampered">是否检测到系统时间回拨（true 时 <paramref name="Status"/> 必为 Locked）。</param>
public sealed record LicenseState(
    LicenseGuardStatus Status,
    LicenseOrigin Origin,
    LicenseKind? Kind,
    DateTimeOffset? NotAfter,
    int GraceDays,
    int RemainingDays,
    string DeviceCode,
    string? LicenseNo,
    string? Message,
    DateTimeOffset EvaluatedAtUtc,
    bool ClockTampered)
{
    /// <summary>
    /// 本次判定是否真的联系上了授权服务器：<c>null</c> = 本次未做在线查询（启动路径的
    /// <see cref="ILicenseService.EvaluateLocalAsync"/>），<c>false</c> = 查过但不通。
    /// 界面需要它区分“服务器断开”与“服务器明确回复无授权/已吊销”，不能拿 <see cref="Message"/> 文本比。
    /// </summary>
    public bool? OnlineReachable { get; init; }

    /// <summary>
    /// 服务端下发的**事实态**（Active/Unlicensed/Revoked/Suspended/…，无快照时 <c>null</c>）。
    /// 最终判定把它压成了 <see cref="LicenseGuardStatus.Locked"/>，但界面仍需知道“是不是管理端意志”：
    /// 吊销/暂停下离线授权码不能推翻（见 <c>LicenseService.Evaluate</c> 规则 1），
    /// 因此这两种情况不该再摆一个注定无效的录码入口。
    /// </summary>
    public LicenseStatusKind? ServerStatus { get; init; }

    /// <summary>
    /// 在线查询未取得可判定答复时的原因（平台业务报文原文或传输层说明）。
    /// 只用于界面/日志展示，判定与验签一律不采信这段文本。
    /// </summary>
    public string? QueryMessage { get; init; }

    /// <summary>
    /// 本次快照是否真的由授权判定产出（fail-closed 的“证据”位）。
    /// <para>
    /// 只有 <see cref="LicenseService"/> 的判定主体跑完才会置 <c>true</c>；
    /// 进程初始态 <see cref="Unknown"/>、判定过程抛异常后沿用的上一次状态、取消等路径都是 <c>false</c>。
    /// 启动门禁必须同时看 <see cref="CanRun"/> 与本属性，否则“异常 → 保持 Unknown（Unmanaged）→ 放行”
    /// 就是一条“让校验失败即可使用”的路。
    /// </para>
    /// </summary>
    public bool Evaluated { get; init; }

    /// <summary>是否允许继续使用（启动拦截只看这一个值）。</summary>
    public bool CanRun => Status != LicenseGuardStatus.Locked;

    /// <summary>
    /// 进程内的初始态：尚未校验。
    /// <para>
    /// 表面看是 <see cref="LicenseGuardStatus.Unmanaged"/>（不限制），但 <see cref="Evaluated"/> 为 <c>false</c>，
    /// 启动门禁会把它当成“还没判”，先去判定；判定完才是真结论。
    /// </para>
    /// </summary>
    public static LicenseState Unknown(string deviceCode) => new(
        LicenseGuardStatus.Unmanaged,
        LicenseOrigin.None,
        null,
        null,
        0,
        0,
        deviceCode,
        null,
        null,
        DateTimeOffset.MinValue,
        false)
    {
        Evaluated = false,
    };
}

/// <summary>
/// 极简“带当前值”的 <see cref="IObservable{T}"/> 源（BehaviorSubject 语义：新订阅立即收到最新值）。
/// 与 <c>ConnectionStateSource</c> 同一实现口径：纯 BCL，不引第三方响应式库。
/// </summary>
internal sealed class LicenseStateSource : IObservable<LicenseState>
{
    private readonly object _gate = new();
    private readonly List<IObserver<LicenseState>> _observers = [];
    private LicenseState _current;

    public LicenseStateSource(LicenseState initial)
    {
        _current = initial;
    }

    public LicenseState Current
    {
        get { lock (_gate) { return _current; } }
    }

    public void OnNext(LicenseState value)
    {
        IObserver<LicenseState>[] snapshot;
        lock (_gate)
        {
            _current = value;
            snapshot = [.. _observers];
        }

        foreach (IObserver<LicenseState> observer in snapshot)
        {
            observer.OnNext(value);
        }
    }

    public IDisposable Subscribe(IObserver<LicenseState> observer)
    {
        LicenseState initial;
        lock (_gate)
        {
            initial = _current;
            _observers.Add(observer);
        }

        observer.OnNext(initial);
        return new Subscription(this, observer);
    }

    private void Unsubscribe(IObserver<LicenseState> observer)
    {
        lock (_gate)
        {
            _observers.Remove(observer);
        }
    }

    private sealed class Subscription(LicenseStateSource source, IObserver<LicenseState> observer) : IDisposable
    {
        private LicenseStateSource? _source = source;

        public void Dispose()
        {
            LicenseStateSource? s = Interlocked.Exchange(ref _source, null);
            s?.Unsubscribe(observer);
        }
    }
}
