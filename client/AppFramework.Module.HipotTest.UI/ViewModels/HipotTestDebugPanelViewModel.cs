// ============================================================================
//  文件：HipotTestDebugPanelViewModel.cs
//  说明：绝缘耐压测试设备调试工位卡片 ViewModel（实现宿主契约 IDeviceDebugStationPanel）。
//        由模块描述符按工位创建，交宿主统一调试页经隐式模板渲染。
//        功能：
//        - 仪器状态显示：按工位绑定仪器名 + 类别 Instrument + TypeId TH9110 从硬件注册表解析
//          （未绑定/未命中回退首台），200ms 刷新（宿主驱动）仅状态变化时更新文本；
//        - 常用命令按钮：读状态（*IDN?）/ 查询结果（FETCh?）；手动启动（FUNC:START，总线模式）
//          独立一行并带「恢复心跳时间」输入框（默认 70s）；
//        - 手动启动成功后开启监视窗：挂起统一心跳（防仪器忙误判失联关串口 abort 手动测试，
//          与 TestingState 自动流程同源），期间 FETCh? 定时轮询 + 订阅 DataReceived 自动返回帧，
//          回显完整指令返回值；终结帧收到或恢复时间到期后自动解除心跳挂起；
//        - 自定义命令输入 + 响应回显（最多保留固定行数，超出移除最旧）；
//        - 站台测试中（IsTesting）时禁用命令区，避免与自动化流程指令互踩。
//        协议依据：TH9110 使用说明书 VER1.6 第 5 章指令集（指令文本统一取 Th9110Commands）。
// ============================================================================

using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.HipotTest.Models;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.HipotTest.UI.ViewModels
{
    /// <summary>
    /// 单工位绝缘耐压调试卡片：仪器连接状态 + 常用命令 + 自定义命令回显。
    /// 命令执行期间与站台自动化测试期间禁用命令区（IsBusy / IsTesting 门控）。
    /// </summary>
    public sealed class HipotTestDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel
    {
        /// <summary>单条命令响应超时（调试用途；短于仪器长测试流程，避免误吞）</summary>
        private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);

        /// <summary>手动启动监视窗的 FETCh? 状态帧轮询间隔（回显中间测试数据）</summary>
        private static readonly TimeSpan ManualPollInterval = TimeSpan.FromSeconds(5);

        /// <summary>响应回显最大保留行数（超出移除最旧，防长时间积累）</summary>
        private const int MaxResponseLines = 500;

        private readonly IHardwareRegistry _registry;
        private readonly IStationRuntimeProvider _runtimeProvider;

        /// <summary>工位绑定的仪器实例名（空 = 未绑定，解析时回退首台 TH9110）</summary>
        private readonly string _instrumentName;

        /// <summary>最近一次仪器状态签名（名称|连接状态；200ms 刷新仅变化时更新文本）</summary>
        private string _lastSignature = string.Empty;

        private bool _isStationTesting;
        private bool _isManualWatchActive;
        private CancellationTokenSource? _manualWatchCts;

        private string _instrumentNameText = string.Empty;
        private string _connectionStateText = "-";
        private bool _isConnected;
        private bool _isBusy;
        private string _customCommand = string.Empty;
        private double _restoreHeartbeatSeconds = DefaultRestoreHeartbeatSeconds;

        /// <summary>手动启动后恢复心跳的默认等待秒数</summary>
        private const double DefaultRestoreHeartbeatSeconds = 125;

        /// <param name="registry">硬件注册表（按类别 Instrument + TypeId TH9110 解析仪表）</param>
        /// <param name="runtimeProvider">工位运行时提供者（读取本工位 IsTesting 以门控命令）</param>
        /// <param name="stationName">工位名称（与状态机/运行时同名）</param>
        /// <param name="stationNumber">工位号（从 1 开始）</param>
        /// <param name="instrumentName">工位绑定的仪器实例名（空 = 未绑定，解析时回退首台 TH9110）</param>
        public HipotTestDebugPanelViewModel(
            IHardwareRegistry registry,
            IStationRuntimeProvider runtimeProvider,
            string stationName,
            int stationNumber,
            string instrumentName)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _runtimeProvider = runtimeProvider ?? throw new ArgumentNullException(nameof(runtimeProvider));
            StationName = stationName;
            StationNumber = stationNumber;
            _instrumentName = instrumentName ?? string.Empty;

            ReadIdentityCommand = ReactiveCommand.CreateFromTask(ReadIdentityAsync);
            TriggerCommand = ReactiveCommand.CreateFromTask(TriggerAsync);
            FetchResultCommand = ReactiveCommand.CreateFromTask(FetchResultAsync);
            SendCustomCommandCommand = ReactiveCommand.CreateFromTask(SendCustomCommandAsync);
            ClearResponseCommand = ReactiveCommand.Create(ResponseLines.Clear);

            // 首帧文本（后续由宿主 200ms RefreshRealtime 增量刷新）
            RefreshTexts();
        }

        #region 契约实现（宿主统一调试页驱动）

        /// <inheritdoc />
        public string StationName { get; }

        /// <inheritdoc />
        public int StationNumber { get; }

        /// <inheritdoc />
        /// <remarks>200ms 定时调用：仅仪器引用/连接状态变化时更新文本（轻量签名判等）。</remarks>
        public void RefreshRealtime()
        {
            IInstrumentDevice? instrument = ResolveInstrument();
            string signature = instrument is null
                ? "none"
                : $"{instrument.Name}|{instrument.State}";
            if (signature != _lastSignature)
            {
                _lastSignature = signature;
                ApplyInstrument(instrument);
            }

            // 站台测试中判定（门控命令区，避免与自动化流程指令互踩）
            IStationRuntime? runtime = _runtimeProvider.GetRuntime(StationName);
            bool isTesting = runtime?.IsTesting == true;
            if (isTesting != _isStationTesting)
            {
                _isStationTesting = isTesting;
                this.RaisePropertyChanged(nameof(CanSendCommands));
            }
        }

        /// <inheritdoc />
        /// <remarks>语言切换时重算仪器状态文本。</remarks>
        public void RefreshTexts()
        {
            IInstrumentDevice? instrument = ResolveInstrument();
            _lastSignature = instrument is null
                ? "none"
                : $"{instrument.Name}|{instrument.State}";
            ApplyInstrument(instrument);
        }

        /// <inheritdoc />
        public Task InitializeAsync()
        {
            RefreshRealtime();
            return Task.CompletedTask;
        }

        #endregion

        #region 仪器状态显示

        /// <summary>仪器名文本（未发现仪器时为本地化提示）</summary>
        public string InstrumentNameText
        {
            get => _instrumentNameText;
            private set => this.RaiseAndSetIfChanged(ref _instrumentNameText, value);
        }

        /// <summary>连接状态文本（本地化）</summary>
        public string ConnectionStateText
        {
            get => _connectionStateText;
            private set => this.RaiseAndSetIfChanged(ref _connectionStateText, value);
        }

        /// <summary>是否已连接（视图据此前景色）</summary>
        public bool IsConnected
        {
            get => _isConnected;
            private set => this.RaiseAndSetIfChanged(ref _isConnected, value);
        }

        /// <summary>命令区可用（非测试中、无命令执行中且无手动监视窗进行中）</summary>
        public bool CanSendCommands => !_isStationTesting && !_isBusy && !_isManualWatchActive;

        /// <summary>命令执行中（防重入禁用）</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isBusy, value);
                this.RaisePropertyChanged(nameof(CanSendCommands));
            }
        }

        /// <summary>
        /// 按「工位绑定仪器名 + 类别=Instrument 且 TypeId=TH9110」解析仪表：
        /// 绑定名非空 → 精确匹配（名称忽略大小写）；未绑定/未命中 → 回退首台。无匹配返回 null。
        /// （200ms 高频调用，命中失败不记日志；警告日志由上下文在测试启动时输出）
        /// </summary>
        private IInstrumentDevice? ResolveInstrument()
        {
            IInstrumentDevice? bound = null;
            IInstrumentDevice? first = null;
            foreach (IHardwareDevice device in _registry.Devices)
            {
                if (device.Category == HardwareCategory.Instrument
                    && string.Equals(device.TypeId, HardwareDeviceTypes.TH9110, StringComparison.OrdinalIgnoreCase)
                    && device is IInstrumentDevice instrument)
                {
                    first ??= instrument;
                    if (_instrumentName.Length > 0
                        && string.Equals(instrument.Name, _instrumentName, StringComparison.OrdinalIgnoreCase))
                    {
                        bound ??= instrument;
                    }
                }
            }

            return bound ?? first;
        }

        private void ApplyInstrument(IInstrumentDevice? instrument)
        {
            if (instrument is null)
            {
                InstrumentNameText = LanguageManager.Instance["HIP_Dbg_InstrumentNone"];
                ConnectionStateText = "-";
                IsConnected = false;
                return;
            }

            InstrumentNameText = instrument.Name;
            ConnectionStateText = DescribeState(instrument.State);
            IsConnected = instrument.State == HardwareConnectionState.Connected;
        }

        /// <summary>连接状态 → 本地化文本</summary>
        private static string DescribeState(HardwareConnectionState state) => state switch
        {
            HardwareConnectionState.Connected => LanguageManager.Instance["HIP_Dbg_Conn_Connected"],
            HardwareConnectionState.Connecting => LanguageManager.Instance["HIP_Dbg_Conn_Connecting"],
            HardwareConnectionState.Error => LanguageManager.Instance["HIP_Dbg_Conn_Error"],
            _ => LanguageManager.Instance["HIP_Dbg_Conn_Disconnected"],
        };

        #endregion

        #region 命令交互

        /// <summary>自定义命令输入（回车/发送按钮执行）</summary>
        public string CustomCommand
        {
            get => _customCommand;
            set => this.RaiseAndSetIfChanged(ref _customCommand, value);
        }

        /// <summary>手动启动后恢复心跳的等待秒数（监视窗时长上限；默认 70s，视图输入框双向绑定）</summary>
        public double RestoreHeartbeatSeconds
        {
            get => _restoreHeartbeatSeconds;
            set => this.RaiseAndSetIfChanged(ref _restoreHeartbeatSeconds, value);
        }

        /// <summary>响应回显行（含发送命令 "&gt; "、响应 "&lt; "、错误 "! " 前缀）</summary>
        public ObservableCollection<string> ResponseLines { get; } = [];

        /// <summary>读状态命令（*IDN?）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ReadIdentityCommand { get; }

        /// <summary>手动启动命令（FUNC:START；仅总线模式有效，成功后开启心跳挂起+完整回显监视窗）</summary>
        public ReactiveCommand<RxVoid, RxVoid> TriggerCommand { get; }

        /// <summary>查询测试结果命令（FETCh?）</summary>
        public ReactiveCommand<RxVoid, RxVoid> FetchResultCommand { get; }

        /// <summary>发送自定义命令（按查询处理：发送并等待一条响应）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SendCustomCommandCommand { get; }

        /// <summary>清空响应回显</summary>
        public ReactiveCommand<RxVoid, RxVoid> ClearResponseCommand { get; }

        private Task ReadIdentityAsync() => RunQueryAsync(Th9110Commands.Identity);

        private Task TriggerAsync() => RunTriggerAsync();

        private Task FetchResultAsync() => RunQueryAsync(Th9110Commands.FetchResults);

        private Task SendCustomCommandAsync()
        {
            string command = CustomCommand?.Trim() ?? string.Empty;
            return command.Length == 0
                ? Task.CompletedTask
                : RunQueryAsync(command);
        }

        /// <summary>发送查询并等待一条响应（未连接/超时等异常回显到输出区，不外抛）。</summary>
        private async Task RunQueryAsync(string command)
        {
            IInstrumentDevice? instrument = ResolveInstrument();
            if (instrument is null)
            {
                AppendResponse(LanguageManager.Instance["HIP_Dbg_InstrumentNone"]);
                return;
            }

            if (instrument.State != HardwareConnectionState.Connected)
            {
                AppendResponse(LanguageManager.Instance["HIP_Dbg_NotConnected"]);
                return;
            }

            IsBusy = true;
            try
            {
                AppendResponse($"> {command}");
                using CancellationTokenSource cts = new(CommandTimeout);
                string response = await instrument.QueryAsync(command, cts.Token).ConfigureAwait(false);
                AppendResponse($"< {response}");
            }
            catch (Exception ex)
            {
                AppendResponse($"! {ex.Message}");
                AppLogger.Warn($"[{StationName}] 仪器调试命令「{command}」失败：{ex.Message}", "HipotTest", category: LogCategory.Device);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// 手动启动：发送 FUNC:START 后开启监视窗（挂起心跳 + 回显完整指令返回值）；
        /// 发送失败不开窗（错误回显到输出区，不外抛）。
        /// </summary>
        private async Task RunTriggerAsync()
        {
            IInstrumentDevice? instrument = ResolveInstrument();
            if (instrument is null)
            {
                AppendResponse(LanguageManager.Instance["HIP_Dbg_InstrumentNone"]);
                return;
            }

            if (instrument.State != HardwareConnectionState.Connected)
            {
                AppendResponse(LanguageManager.Instance["HIP_Dbg_NotConnected"]);
                return;
            }

            IsBusy = true;
            try
            {
                AppendResponse($"> {Th9110Commands.StartTest}");
                using CancellationTokenSource cts = new(CommandTimeout);
                await instrument.SendAsync(Th9110Commands.StartTest, cts.Token).ConfigureAwait(false);
                AppendResponse(LanguageManager.Instance["HIP_Dbg_SentOk"]);
            }
            catch (Exception ex)
            {
                AppendResponse($"! {ex.Message}");
                AppLogger.Warn($"[{StationName}] 仪器调试命令「{Th9110Commands.StartTest}」失败：{ex.Message}", "HipotTest", category: LogCategory.Device);
                return;
            }
            finally
            {
                IsBusy = false;
            }

            StartManualWatch(instrument);
        }

        /// <summary>
        /// 开启手动监视窗：挂起统一心跳（防仪器忙时探测失败误判失联关串口），期间
        /// FETCh? 定时轮询状态帧 + 订阅 DataReceived 自动终帧，全部回显到输出区；
        /// 双步终结论收到或 RestoreHeartbeatSeconds 到期后退出（退订事件、解除心跳挂起）。
        /// 重入防护：已有窗口进行中时不重复开启。
        /// </summary>
        private void StartManualWatch(IInstrumentDevice instrument)
        {
            if (_manualWatchCts is not null)
            {
                return;
            }

            CancellationTokenSource watch = new(TimeSpan.FromSeconds(RestoreHeartbeatSeconds));
            _manualWatchCts = watch;
            SetManualWatchActive(true);
            CancellationToken token = watch.Token;

            _ = Task.Run(async () =>
            {
                // 挂起期 OnProbeAliveAsync 直接判活不发指令（引用计数租约，Dispose 解除）
                using IDisposable? lease = (instrument as IInstrumentHeartbeatControl)?.SuppressHeartbeat();

                void OnInstrumentData(object? sender, InstrumentDataReceivedEventArgs e)
                {
                    string frame = e.Data.Trim();
                    AppendResponse($"< {frame}");
                    // 自动返回的终帧（双步终结论）：提前收窗，早于轮询恢复心跳
                    if (IsAllStepsFinal(HipotTestResponseParser.Parse(frame)))
                    {
                        watch.Cancel();
                    }
                }

                instrument.DataReceived += OnInstrumentData;
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        await Task.Delay(ManualPollInterval, token).ConfigureAwait(false);

                        // FETCh? 状态帧轮询：测试中返回当前步骤实测值（未完成步骤 "-----" 占位），
                        // 回显供调试页观察中间数据；轮询失败不中断等待（仪器瞬时不响应属正常）
                        try
                        {
                            using CancellationTokenSource query = new(CommandTimeout);
                            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, query.Token);
                            string response = await instrument.QueryAsync(Th9110Commands.FetchResults, linked.Token).ConfigureAwait(false);
                            AppendResponse($"< {response.Trim()}");
                            if (IsAllStepsFinal(HipotTestResponseParser.Parse(response)))
                            {
                                break;
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            AppendResponse($"! {ex.Message}");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // 恢复时间到期/提前完成：正常退出路径
                }
                finally
                {
                    instrument.DataReceived -= OnInstrumentData;
                    _manualWatchCts = null;
                    SetManualWatchActive(false);
                    watch.Dispose();
                    // lease 随 using 退出解除——统一心跳探测恢复
                    AppendResponse(LanguageManager.Instance["HIP_Dbg_HeartbeatResumed"]);
                }
            }, CancellationToken.None);
        }

        /// <summary>手动监视窗激活状态（跨线程更新，门控命令区）</summary>
        private void SetManualWatchActive(bool active)
            => ExecuteOnUIThread(() =>
            {
                _isManualWatchActive = active;
                this.RaisePropertyChanged(nameof(CanSendCommands));
            });

        /// <summary>
        /// 双步终结论判据（与模块侧 HipotResultTracker 同源口径）：所有已收步骤均为
        /// 终结论（非 "-----" 占位）且 DC/IR 两步齐备；仅用于监视窗提前收窗。
        /// </summary>
        private static bool IsAllStepsFinal(IReadOnlyList<HipotStepResult> steps)
        {
            if (steps.Count == 0)
            {
                return false;
            }

            bool hasDc = false;
            bool hasIr = false;
            foreach (HipotStepResult step in steps)
            {
                if (!step.HasFinalVerdict)
                {
                    return false;
                }

                hasDc |= HipotTestResponseParser.IsDcMode(step.Mode);
                hasIr |= HipotTestResponseParser.IsIrMode(step.Mode);
            }

            return hasDc && hasIr;
        }

        /// <summary>追加一行回显（切回 UI 线程；超出上限移除最旧）</summary>
        private void AppendResponse(string line)
        {
            ExecuteOnUIThread(() =>
            {
                if (ResponseLines.Count >= MaxResponseLines)
                {
                    ResponseLines.RemoveAt(0);
                }

                ResponseLines.Add(line);
            });
        }

        #endregion
    }
}
