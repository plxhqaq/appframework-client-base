// ============================================================================
//  文件：InternalResistanceDebugPanelViewModel.cs
//  说明：内腔电阻设备调试工位卡片 ViewModel（实现宿主契约 IDeviceDebugStationPanel）。
//        - 仪器按工位上下文实时解析（ResolveInstrument），未解析到显示本地化「仪器未连接」；
//        - 预置命令按钮（*IDN? / TRIG / DISP:PAGE? / COMP:STAT? / SYST:MEASMODE?）取自
//          Th2518A30Commands（SCPI 拼写单点维护），另有自由输入的发送/查询；
//        - 全部命令经共享 InternalResistanceInstrumentGate 与自动化测试串行（双子站共用一台仪器）；
//        - 闸等待与命令超时独立计时；命令期经 IInstrumentHeartbeatControl 挂起统一心跳；
//        - 命令执行中、结束后 2s 内以及站台测试中禁止重入（避免与自动化流程指令互踩）。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InternalResistance.Instrument;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.InternalResistance.UI.ViewModels;

/// <summary>
/// 单工位内腔电阻调试卡片：仪器状态 + 预置命令 + 自由命令 + 响应回显。
/// 命令经共享仪器闸串行（与状态机测试同一把闸），执行期与冷却期禁用命令区。
/// </summary>
public sealed class InternalResistanceDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel
{
    /// <summary>仪器闸等待上限（独立计时：测试占闸时不消耗命令自身的超时预算）</summary>
    private static readonly TimeSpan GateWaitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>单条命令超时（自持闸后才开始计时）：调试用途短于档案触发超时，避免长期占闸</summary>
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);

    /// <summary>命令结束后的冷却窗口：2s 内禁止重入（防操作员连点打乱仪器状态）</summary>
    private static readonly TimeSpan CommandCooldown = TimeSpan.FromSeconds(2);

    /// <summary>响应回显最大保留行数（超出移除最旧，防长时间积累）</summary>
    private const int MaxResponseLines = 200;

    private readonly InternalResistanceContext _context;
    private readonly InstrumentCommandCoordinator _coordinator;
    private readonly Queue<string> _responseLines = new();

    /// <summary>最近一次仪器状态签名（名称|连接状态；200ms 刷新仅变化时更新文本）</summary>
    private string _lastSignature = string.Empty;

    private bool _isStationTesting;
    private string _instrumentNameText = string.Empty;
    private bool _isConnected;
    private bool _isBusy;
    private string _commandText = string.Empty;
    private string _responseText = string.Empty;

    /// <param name="context">本工位内腔电阻上下文（仪器解析与测试中判定）</param>
    /// <param name="coordinator">共享仪器逻辑命令协调器（与子站执行器同一实例）</param>
    public InternalResistanceDebugPanelViewModel(InternalResistanceContext context, InstrumentCommandCoordinator coordinator)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

        IdentityCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.Identity, query: true));
        TriggerCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.TriggerStar, query: true));
        DisplayPageCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.DisplayPageQuery, query: true));
        DisplayPageMeasureCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.DisplayPageMeasure, query: false));
        FetchCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.Fetch, query: true));
        ComparatorStateCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.ComparatorStateQuery, query: true));
        ComparatorOnCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.ComparatorOn, query: false));
        ComparatorOffCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.ComparatorOff, query: false));
        MeasureModeCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.MeasureModeQuery, query: true));
        ExecuteAdjustmentCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.ExecuteAdjustment, query: false));
        ClearAdjustmentCommand = ReactiveCommand.CreateFromTask(() => RunAsync(Th2518A30Commands.ClearAdjustment, query: false));
        SendCommand = ReactiveCommand.CreateFromTask(() => RunAsync(CommandText, query: false));
        QueryCommand = ReactiveCommand.CreateFromTask(() => RunAsync(CommandText, query: true));
        ClearResponseCommand = ReactiveCommand.Create(ClearResponse);

        // 首帧文本（后续由宿主 200ms RefreshRealtime 增量刷新）
        RefreshTexts();
    }

    #region 契约实现（宿主统一调试页驱动）

    /// <inheritdoc />
    public string StationName => _context.StationName;

    /// <inheritdoc />
    public int StationNumber => _context.StationNumber;

    /// <inheritdoc />
    /// <remarks>200ms 定时调用：仅仪器引用/连接状态/测试中状态变化时更新（轻量签名判等）。</remarks>
    public void RefreshRealtime()
    {
        IInstrumentDevice? instrument = _context.ResolveInstrument();
        string signature = instrument is null ? "none" : $"{instrument.Name}|{instrument.State}";
        if (signature != _lastSignature)
        {
            _lastSignature = signature;
            ApplyInstrument(instrument);
        }

        bool isTesting = _context.IsTesting;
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
        IInstrumentDevice? instrument = _context.ResolveInstrument();
        _lastSignature = instrument is null ? "none" : $"{instrument.Name}|{instrument.State}";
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

    /// <summary>仪器名文本（未解析到仪器时为本地化「仪器未连接」提示）</summary>
    public string InstrumentNameText
    {
        get => _instrumentNameText;
        private set => this.RaiseAndSetIfChanged(ref _instrumentNameText, value);
    }

    /// <summary>是否已连接（视图据此前景色）</summary>
    public bool IsConnected
    {
        get => _isConnected;
        private set => this.RaiseAndSetIfChanged(ref _isConnected, value);
    }

    /// <summary>命令区可用（非测试中且无命令执行/冷却中）</summary>
    public bool CanSendCommands => !_isStationTesting && !_isBusy;

    /// <summary>命令执行中（含闸等待与 2s 冷却，防重入）</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanSendCommands));
        }
    }

    private void ApplyInstrument(IInstrumentDevice? instrument)
    {
        InstrumentNameText = instrument?.Name ?? NotConnectedText();
        IsConnected = instrument?.State == HardwareConnectionState.Connected;
    }

    /// <summary>本地化「仪器未连接」提示（绑定名优先，未绑定用工位名占位）。</summary>
    private string NotConnectedText()
    {
        string template = LanguageManager.Instance.TryGet("IR_Err_InstrumentNotConnected") ?? "仪器未连接：{0}";
        string target = _context.InstrumentName.Length > 0 ? _context.InstrumentName : _context.StationName;
        return string.Format(template, target);
    }

    #endregion

    #region 命令交互

    /// <summary>自由命令输入（发送/查询按钮共用）</summary>
    public string CommandText
    {
        get => _commandText;
        set => this.RaiseAndSetIfChanged(ref _commandText, value);
    }

    /// <summary>响应回显（命令 "&gt; "、响应 "&lt; "、错误 "! " 前缀；最多保留 <see cref="MaxResponseLines"/> 行）</summary>
    public string ResponseText
    {
        get => _responseText;
        private set => this.RaiseAndSetIfChanged(ref _responseText, value);
    }

    /// <summary>读仪器标识（*IDN?）</summary>
    public ReactiveCommand<RxVoid, RxVoid> IdentityCommand { get; }

    /// <summary>触发一次测量（TRIG，无响应）</summary>
    public ReactiveCommand<RxVoid, RxVoid> TriggerCommand { get; }

    /// <summary>查询当前显示页（DISP:PAGE?）</summary>
    public ReactiveCommand<RxVoid, RxVoid> DisplayPageCommand { get; }

    /// <summary>切换显示页到测量页（DISP:PAGE MEAS）</summary>
    public ReactiveCommand<RxVoid, RxVoid> DisplayPageMeasureCommand { get; }

    /// <summary>读取最近一次测量结果（FETC?）</summary>
    public ReactiveCommand<RxVoid, RxVoid> FetchCommand { get; }

    /// <summary>查询比较器开关状态（COMP:STAT?）</summary>
    public ReactiveCommand<RxVoid, RxVoid> ComparatorStateCommand { get; }

    /// <summary>打开比较器（COMP:STAT ON）</summary>
    public ReactiveCommand<RxVoid, RxVoid> ComparatorOnCommand { get; }

    /// <summary>关闭比较器（COMP:STAT OFF）</summary>
    public ReactiveCommand<RxVoid, RxVoid> ComparatorOffCommand { get; }

    /// <summary>查询测量模式（SYST:MEASMODE?）</summary>
    public ReactiveCommand<RxVoid, RxVoid> MeasureModeCommand { get; }

    /// <summary>执行调零校正（FUNC:ADJ:EXE）</summary>
    public ReactiveCommand<RxVoid, RxVoid> ExecuteAdjustmentCommand { get; }

    /// <summary>清除调零校正数据（FUNC:ADJ:CLEAR）</summary>
    public ReactiveCommand<RxVoid, RxVoid> ClearAdjustmentCommand { get; }

    /// <summary>发送自由命令（不等待响应）</summary>
    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }

    /// <summary>查询自由命令（发送并等待一条响应）</summary>
    public ReactiveCommand<RxVoid, RxVoid> QueryCommand { get; }

    /// <summary>清空响应回显区</summary>
    public ReactiveCommand<RxVoid, RxVoid> ClearResponseCommand { get; }

    /// <summary>
    /// 执行一条命令：经共享仪器闸串行（与自动化测试互斥），异常回显不抛出；
    /// 闸等待独立计时（被测试占闸不缩短命令自身预算），自持闸后才起命令级 CTS；
    /// 命令期经 <see cref="IInstrumentHeartbeatControl"/> 挂起统一心跳（与执行器同一能力）；
    /// 命令结束（含失败）后保持 2s 忙态再放开命令区。
    /// </summary>
    private async Task RunAsync(string command, bool query)
    {
        string text = command?.Trim() ?? string.Empty;
        if (text.Length == 0 || !CanSendCommands)
        {
            return;
        }

        IsBusy = true;
        try
        {
            IInstrumentDevice? instrument = _context.ResolveInstrument();
            if (instrument is null || instrument.State != HardwareConnectionState.Connected)
            {
                ApplyInstrument(instrument);
                AppendResponse(NotConnectedText());
                return;
            }

            AppendResponse($"> {text}");

            // 协调器将闸等待与命令预算分开计时，并在整个逻辑命令及设备清理期间挂起心跳。
            await _coordinator.ExecuteAsync(instrument, async operationToken =>
            {
                using CancellationTokenSource cts = new(CommandTimeout);
                InstrumentCommandAdapter adapter = new(instrument);
                if (query)
                {
                    string response = await adapter.QueryAsync(text, CommandTimeout, operationToken);
                    AppendResponse($"< {response}");
                }
                else
                {
                    await adapter.SendAsync(text, operationToken);
                    AppendResponse("< OK");
                }
                return true;
            }, CancellationToken.None, GateWaitTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppendResponse($"! {ex.Message}");
            AppLogger.Warn(
                $"[{StationName}] 仪器调试命令「{command}」失败：{ex.Message}",
                "InternalResistance",
                category: LogCategory.Device);
        }
        finally
        {
            await Task.Delay(CommandCooldown);
            IsBusy = false;
        }
    }

    /// <summary>追加一行回显（超出上限移除最旧）。</summary>
    private void AppendResponse(string line)
    {
        _responseLines.Enqueue(line);
        while (_responseLines.Count > MaxResponseLines)
        {
            _responseLines.Dequeue();
        }

        ResponseText = string.Join(Environment.NewLine, _responseLines);
    }

    /// <summary>清空响应回显队列与显示文本。</summary>
    private void ClearResponse()
    {
        _responseLines.Clear();
        ResponseText = string.Empty;
    }

    #endregion
}
