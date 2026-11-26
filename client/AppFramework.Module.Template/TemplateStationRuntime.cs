// ============================================================================
//  文件：TemplateStationRuntime.cs
//  说明：工位运行时抽象 IStationRuntime 的五段式骨架（订阅通道 / 握手 / 空闲轮询 /
//        重绑 / UI 快照）。当前为可编译空实现（成员多抛 NotImplementedException），
//        实现者按本模块语义填充。参照样板：AppFramework.Module.TorqueTest\TorqueTestContext。
//  提示：常规单测试工位直接实现本接口即可；复合工位（一个逻辑工位含 N 个并行子测试、
//        各自档案，如按键）在本类内部聚合 N 个子运行时，对外仍暴露单一工位身份，
//        并由模块提供自定义主页（见描述符 CreateStationViewModel）。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.Template
{
    /// <summary>
    /// 模板工位运行时骨架（实现 <see cref="IStationRuntime"/>）。
    /// </summary>
    public sealed class TemplateStationRuntime : IStationRuntime
    {
        /// <summary>模块稳定标识（档案分区键 / 工位模块绑定键）。置于逻辑段，供描述符与档案段共用，避免 UI→逻辑回指。</summary>
        public const string ModuleIdValue = "Template";

        private readonly StationRuntimeRequest _request;

        public TemplateStationRuntime(StationRuntimeRequest request)
        {
            _request = request;
            // TODO: 构造本模块状态机 / 订阅采集通道数据源（沿用 ICollectorChannelSource.Subscribe）
        }

        // ===== 身份与档案 =====

        /// <inheritdoc />
        public string ModuleId => ModuleIdValue;

        /// <inheritdoc />
        public string StationName => _request.StationName;

        /// <inheritdoc />
        public int StationNumber => _request.StationNumber;

        /// <inheritdoc />
        public string ProfileName { get; set; } = string.Empty;

        /// <inheritdoc />
        public TestProfile? Profile { get; set; }

        /// <inheritdoc />
        public object? ModuleProfileSection => Profile?.ModuleSection;

        /// <inheritdoc />
        public IStateMachine StateMachine
            => throw new NotImplementedException("TODO: 返回本工位状态机实例");

        // ===== 生命周期与状态判定 =====

        /// <inheritdoc />
        public bool IsIdle => throw new NotImplementedException("TODO: 映射本模块空闲态判定");

        /// <inheritdoc />
        public bool IsTesting => throw new NotImplementedException("TODO: 映射本模块测试进行态判定");

        /// <inheritdoc />
        public RuntimePhase GetPhase(string stateName)
            => throw new NotImplementedException("TODO: 把本模块状态名映射为通用生命周期阶段");

        /// <inheritdoc />
        public Task StartFromIdleAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException("TODO: 空闲时由用户确认条码发起一轮测试");

        /// <inheritdoc />
        public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
            => throw new NotImplementedException("TODO: 提交序列号并按阶段联动（空闲发起/校验期覆盖/清零窗口撤回重验）");

        /// <inheritdoc />
        public Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException("TODO: 清空挂起/已校验序列号，校验窗口回退待机");

        /// <inheritdoc />
        public void SetPendingBarcode(string barcode)
        {
            // TODO: 缓存待处理条码，供序列号校验态消费
        }

        /// <inheritdoc />
        public int ScanTimeoutMs { get; set; }

        /// <inheritdoc />
        public Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default)
        {
            // TODO: 置抢占待领取态并写本模块「扫码完成信号」（如 ScanFlag=1），工位留待机等 PLC 选
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default)
        {
            // TODO: 清抢占待领取态并写「扫码完成信号」=0
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source)
        {
            // TODO: 缓存抢占领取来源，供空闲轮询在收到 PLC 启动信号时经 source.ClaimAsync() 领取序列号
        }

        /// <inheritdoc />
        public bool IsScanAwaitingState(string stateName) => false;

        /// <inheritdoc />
        public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        // ===== 主页通用显示面 =====

        /// <inheritdoc />
        public string StationCode => _request.StationName;

        /// <inheritdoc />
        public string CurrentStateDisplayName
            => throw new NotImplementedException("TODO: 返回状态机当前状态的本地化显示名");

        /// <inheritdoc />
        public GraphExecutionResult? CurrentResult => null;

        /// <inheritdoc />
        public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves()
            => throw new NotImplementedException("TODO: 按描述符 DataSources 键产出显示曲线快照");

        /// <inheritdoc />
        public event EventHandler? ResultUpdated;

        /// <inheritdoc />
        public event EventHandler? SerialNumberChanged;

        /// <inheritdoc />
        public event EventHandler<StationErrorEventArgs>? ErrorReported;

        /// <inheritdoc />
        public DateTime? TestStartedAt { get; private set; }

        /// <inheritdoc />
        public DateTime? TestFinishedAt { get; private set; }

        /// <inheritdoc />
        public IPlcClient? PlcClient => null;

        /// <inheritdoc />
        public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
            => throw new NotImplementedException("TODO: 向 PLC 下发当前档案运行参数");

        // ===== 生命周期钩子（编排层统一调度）=====

        /// <inheritdoc />
        public Task OnStationStartedAsync(CancellationToken cancellationToken)
            => throw new NotImplementedException("TODO: 工位启动握手（承接原启动逻辑单工位体）");

        /// <inheritdoc />
        public Task PollIdleAsync(CancellationToken cancellationToken)
            => throw new NotImplementedException("TODO: 空闲轮询单工位体（时序由模块保持）");

        /// <inheritdoc />
        public void RebindCollector(StationCollectorBinding binding)
        {
            // TODO: 热重载重绑采集器通道（沿用既有订阅机制）
        }

        /// <inheritdoc />
        public void RebindPlc(IPlcClient plc, int stationNumber)
        {
            // TODO: 热重载重绑 PLC 客户端与地址基准
        }

        // 触发事件辅助（供子类/内部在结果或序列号变化时调用；消除事件未使用告警）
        private void RaiseResultUpdated() => ResultUpdated?.Invoke(this, EventArgs.Empty);

        private void RaiseSerialNumberChanged() => SerialNumberChanged?.Invoke(this, EventArgs.Empty);
    }
}
