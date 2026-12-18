using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module
{
    // ============================================================================
    // G6-10：原 34+ 成员巨型接口 IStationRuntime 按「谁消费」拆为 7 个职责面，
    // IStationRuntime 退化为聚合 marker（0 自有成员，继承全部面）。
    // 拆分向后兼容：实现者（各模块 Context）与消费者（编排/扫码路由/共享主页）
    // 仍以 IStationRuntime 类型引用，成员签名与语义零变化——只是把「一个大括号」
    // 归拢成「按角色各取所需」。A3b 已把原公开可写委托 OnPreemptiveClaimAsync 收敛为
    // IPreemptiveClaimSource 显式接口 + AttachPreemptiveClaimSource 挂载方法（见 IStationScanRouting）。
    // ============================================================================

    /// <summary>
    /// 身份面：全局唯一工位标识与模块归属（编排/路由据 name 定位，档案据 moduleId 分区）。
    /// 消费者：编排层、扫码路由、共享主页、档案。
    /// </summary>
    public interface IStationIdentity
    {
        /// <summary>所属模块标识（档案/配置分区键）</summary>
        string ModuleId { get; }

        /// <summary>工位名称（全局唯一）</summary>
        string StationName { get; }

        /// <summary>工位序号（主页排序与 PLC 站号）</summary>
        int StationNumber { get; }
    }

    /// <summary>
    /// 档案面：当前测试档案的读写（共享默认主页切换档案时写回）。
    /// 消费者：共享主页、档案持久化。
    /// </summary>
    public interface IStationProfile
    {
        /// <summary>当前档案名（无档案工位为空；共享默认主页切换档案时写回）</summary>
        string ProfileName { get; set; }

        /// <summary>当前档案（通用段 + 数据链共享段；共享默认主页切换档案时写回）</summary>
        TestProfile? Profile { get; set; }

        /// <summary>模块档案段（模块内部按 <see cref="ITestModuleDescriptor.ProfileSectionType"/> 强转）</summary>
        object? ModuleProfileSection { get; }
    }

    /// <summary>
    /// 状态与生命周期面：状态机视图 + 阶段映射 + 编排统一调度的启停/轮询钩子。
    /// 消费者：编排层（启动握手/待机轮询）、共享主页（阶段联动）。
    /// </summary>
    public interface IStationLifecycle
    {
        /// <summary>工位状态机</summary>
        IStateMachine StateMachine { get; }

        /// <summary>是否处于可接受新测试的空闲态（替代 CurrentState==Wait/Stop 判定）</summary>
        bool IsIdle { get; }

        /// <summary>是否处于测试进行中（清零检查/去程/回程等活跃阶段；共享默认主页据此免打扰判定）</summary>
        bool IsTesting { get; }

        /// <summary>把模块状态名映射为通用生命周期阶段（共享默认主页据此刷新序列号区/结果区/重置图表，不认识具体状态常量）</summary>
        RuntimePhase GetPhase(string stateName);

        /// <summary>工位启动握手（承接原 PushStartupHandshakeAsync 单工位体）</summary>
        Task OnStationStartedAsync(CancellationToken cancellationToken);

        /// <summary>空闲轮询单工位体（承接原 PollStandbyFlagAsync 体，时序由模块保持）</summary>
        Task PollIdleAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// 测试命令面：用户/路由发起或干预一轮测试（开始、提交/清空序列号、投递挂起条码）。
    /// 消费者：共享主页（手动输入/确认/清空）、扫码路由（投递序列号）。
    /// </summary>
    public interface IStationCommand
    {
        /// <summary>空闲时由用户确认条码发起一轮测试（等价扫码开始的模块内部事件触发）</summary>
        Task StartFromIdleAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 提交序列号（UI 手动确认）：写入挂起条码并按当前阶段联动——
        /// 空闲发起校验；校验等待期（含校验已过、等 PLC 采集标志 11）新码直接被轮询消费覆盖；
        /// 机构已动（清零检查及以后）属锁窗，覆盖被拒；其余测试中仅挂起不打断。
        /// </summary>
        Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default);

        /// <summary>
        /// 清空序列号：丢弃挂起条码并清除已校验序列号；若仍处于校验窗口（含等 PLC 采集标志 11）
        /// 则回退待机状态，机构已动（清零检查及以后）则不阻断仅清理输入面。
        /// </summary>
        Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 设置待处理的扫码条码（模块内部用：校验状态把等 11 期间到达的新码交回主循环重校验、
        /// 以及抢占领取时写入共享池码）。扫码路由投递序列号统一走 <see cref="SubmitSerialNumberAsync"/>。
        /// </summary>
        void SetPendingBarcode(string barcode);
    }

    /// <summary>
    /// 扫码路由面：等扫码状态判定、超时通知、抢占式扫码协议（广播/清除/领取）。
    /// 消费者：扫码路由（ScanManager）——只认识本面，不理解模块状态常量。
    /// 备注：抢占领取回调以 <see cref="IPreemptiveClaimSource"/> 显式接口 + <see cref="AttachPreemptiveClaimSource"/>
    /// 挂载方法承载（G6-10 / A3b），不再暴露公开可写委托字段。
    /// </summary>
    public interface IStationScanRouting
    {
        /// <summary>
        /// 工位侧等待序列号的超时毫秒（0 = 不限时），由序列号校验驻留循环据此回退。
        /// 开自动扫码时由扫码路由在配置装载/保存点写为枪侧触发超时的同一个值（超时时间统一），
        /// 避免两套计时器各自配值造成“谁先到谁说了算”。
        /// </summary>
        int ScanTimeoutMs { get; set; }

        // ===== 抢占式扫码（多工位共用一枪、首个收到 PLC 启动信号者领取）=====

        /// <summary>
        /// 广播「扫码完成」：置抢占待领取态并写 PLC 扫码完成信号（ScanFlag=1），工位仍留待机等 PLC 选。
        /// 实际序列号不在此传入——领取时经 <see cref="IPreemptiveClaimSource.ClaimAsync"/> 从共享池取最新码。
        /// </summary>
        Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default);

        /// <summary>清除本工位的抢占待领取态（写 ScanFlag=0 + 丢挂起），用于同枪其余空闲工位被清。</summary>
        Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 挂载抢占领取来源（由扫码路由注入）：本工位收到 PLC 启动信号(11/1)时经该来源领取序列号——
        /// 原子取该枪当前最新码、清同枪其余空闲工位扫码完成信号，返回领取到的序列号；无可用码返回 null。
        /// 传 null 复位。取代原「公开可写委托字段」（G6-10 / A3b）：来源以 <see cref="IPreemptiveClaimSource"/>
        /// 显式接口承载，消费者只能挂载、无法读回或改写已注入的来源。
        /// </summary>
        void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source);

        /// <summary>
        /// 某状态名是否为「等待扫码 / 序列号校验」态。扫码路由据此启停工位自动扫码触发
        /// （进入该态启动周期触发，离开则取消），无需认识具体模块状态常量。
        /// </summary>
        bool IsScanAwaitingState(string stateName);

        /// <summary>自动扫码触发超时通知：实现内部放弃当前序列号校验并回退空闲（扫码路由与模块事件解耦）</summary>
        Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 主页显示面：共享 StationViewModel/StationView 仅绑定以下成员，不认识具体模块。
    /// 消费者：共享默认主页（状态/结果/曲线/时间显示与刷新事件）。
    /// </summary>
    public interface IStationPresentation
    {
        /// <summary>工位码（工位标识/序列号显示）</summary>
        string StationCode { get; }

        /// <summary>状态机当前状态的本地化显示名（模块负责本地化）</summary>
        string CurrentStateDisplayName { get; }

        /// <summary>数据链执行结果：测试项/总等级/曲线显示请求（已通用）</summary>
        GraphExecutionResult? CurrentResult { get; }

        /// <summary>图像输出：模块产出的显示曲线（键 + 颜色 + X/Y），主页据此绘图，支持任意数量曲线</summary>
        IReadOnlyList<LiveCurveSnapshot> GetLiveCurves();

        /// <summary>结果就绪，主页刷新测试项/等级</summary>
        event EventHandler? ResultUpdated;

        /// <summary>序列号变化，主页刷新工位码/序列号</summary>
        event EventHandler? SerialNumberChanged;

        /// <summary>
        /// 状态机产生错误消息（超量程急停、超时、PLC 读取失败、校验/清零失败等）时上报，
        /// 供组合根桥接为居中弹窗。设 null 复位（各状态清除错误）不触发。
        /// </summary>
        event EventHandler<StationErrorEventArgs>? ErrorReported;

        /// <summary>本次测试开始时间（未开始时为 null；持久化计时用）</summary>
        DateTime? TestStartedAt { get; }

        /// <summary>本次测试完成时间（未完成时为 null；持久化落库与分目录用）</summary>
        DateTime? TestFinishedAt { get; }

        /// <summary>模块是否自行完成结果持久化与上传（true 时共享主页不再重复保存）</summary>
        bool HandlesResultPersistence => false;

        /// <summary>运行错误由模块在应用内右下角气泡呈现（true 时组合根不再桥接居中阻塞弹窗）</summary>
        bool UsesInAppErrorNotification => false;
    }

    /// <summary>
    /// 硬件面：对上层暴露的最小 PLC 面 + 热重载重绑钩子。
    /// 消费者：共享默认主页（读连接状态/订阅重连/下发运行参数）、编排热重载。
    /// </summary>
    public interface IStationHardware
    {
        /// <summary>
        /// 工位 PLC 客户端（共享默认主页据此读取连接状态并订阅重连事件补发运行参数；
        /// 无 PLC 工位为 null）。属对上层暴露的最小硬件面，便于默认主页零逻辑重写复用既有连接处理。
        /// </summary>
        IPlcClient? PlcClient { get; }

        /// <summary>向 PLC 下发当前档案运行参数（档案切换/PLC 重连时由共享默认主页调用；模块实现具体写入）</summary>
        Task PushRunParametersAsync(CancellationToken cancellationToken = default);

        /// <summary>重绑采集器通道（热重载）</summary>
        void RebindCollector(StationCollectorBinding binding);

        /// <summary>重绑 PLC 客户端（热重载）</summary>
        void RebindPlc(IPlcClient plc, int stationNumber);
    }

    /// <summary>
    /// 抢占领取来源：由扫码路由（<c>ScanManager</c>）实现/提供，供工位运行时在收到 PLC 启动信号(11/1)时
    /// 原子领取该枪当前最新码。取代原 <see cref="IStationScanRouting"/> 上的公开可写委托字段
    /// <c>Func&lt;Task&lt;string?&gt;&gt;? OnPreemptiveClaimAsync</c>（G6-10 / A3b），把「外部反向注入的回调」
    /// 收敛为显式接口：消费者侧只能挂载来源、不能读回或改写。
    /// </summary>
    public interface IPreemptiveClaimSource
    {
        /// <summary>
        /// 领取抢占序列号：原子取该枪当前最新码、清同枪其余空闲工位扫码完成信号，
        /// 返回领取到的序列号；无可用码返回 null。
        /// </summary>
        Task<string?> ClaimAsync();
    }

    /// <summary>
    /// 启动信号驱动自动扫码的工位侧开关（可选能力，按需实现）。
    /// 由扫码路由在配置装载/保存点按本工位绑定枪的自动扫码配置写入：开启后，工位在收到 PLC 启动信号
    /// 且本地无已就绪序列号时进入等待扫码态，由扫码路由按配置间隔触发扫码枪并处理超时；
    /// 本地已有手动设置且未清空的码时，工位直接开始测试、不触发扫码。
    /// 未实现该接口的工位保持各自既有流程。
    /// </summary>
    public interface IStartSignalAutoScan
    {
        /// <summary>本工位绑定的枪是否启用自动扫码（配置级判断，枪连接态在触发时另行校验）</summary>
        bool AutoScanOnStart { get; set; }
    }

    /// <summary>
    /// 工位运行时抽象：编排层、扫码路由与共享主页消费的通用面。
    /// 由各测试模块实现（如 TorqueTestContext），把模块专属的曲线/结果/状态适配成
    /// 与具体测试无关的通用成员。常规单测试工位复用宿主共享默认主页；复合工位
    /// （一个逻辑工位含多个并行子测试、各自档案）由模块内部聚合多子运行时实现，
    /// 对外仍暴露单一工位身份，并由模块提供自定义主页。
    /// <para>
    /// G6-10：本接口是聚合 marker，自身声明 0 个成员，全部能力来自 7 个职责面
    /// （身份/档案/生命周期/命令/扫码路由/显示/硬件）。消费者可按角色只依赖某个面，
    /// 而非整个巨型接口；实现者（各模块 Context）继续实现 marker，向后兼容不变。
    /// </para>
    /// </summary>
    public interface IStationRuntime :
        IStationIdentity,
        IStationProfile,
        IStationLifecycle,
        IStationCommand,
        IStationScanRouting,
        IStationPresentation,
        IStationHardware
    {
    }

    /// <summary>
    /// 工位运行时的通用生命周期阶段：共享默认主页按阶段联动，
    /// 各模块把自己的状态名映射到对应阶段（<see cref="IStationLifecycle.GetPhase"/>）。
    /// </summary>
    public enum RuntimePhase
    {
        /// <summary>空闲/待机（可接受新测试）</summary>
        Idle,

        /// <summary>序列号校验等待（进入时刷新本轮序列号显示并重号预检）</summary>
        BarcodeCheck,

        /// <summary>去程运行开始（重建占位行并重置图表）</summary>
        RunForward,

        /// <summary>测试完成（应用结果并持久化）</summary>
        Completed,

        /// <summary>其他阶段（无联动动作）</summary>
        Other
    }

    /// <summary>
    /// 主页图像输出的通用曲线快照（键 = 模块声明的数据源键，颜色取自 DataSourceDescriptor.DefaultColorHex）。
    /// </summary>
    /// <param name="Key">数据源键（如 Go/Back/Total 或 Go1/Go2）</param>
    /// <param name="ColorHex">曲线颜色（"#RRGGBB"）</param>
    /// <param name="LabelKey">图例文本的本地化资源键（模块提供，如 STV_GoCurve；主页经 LanguageManager 解析）</param>
    /// <param name="X">X 轴数组（与 Y 等长）</param>
    /// <param name="Y">Y 轴数组（与 X 等长）</param>
    public sealed record LiveCurveSnapshot(string Key, string ColorHex, string LabelKey, double[] X, double[] Y);
}
