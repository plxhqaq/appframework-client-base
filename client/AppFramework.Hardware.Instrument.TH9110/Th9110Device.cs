// ============================================================================
//  文件：Th9110Device.cs
//  说明：TH9110 绝缘耐压测试仪设备实现。继承硬件设备基类接入标准硬件管线
//        （注册表/重连/心跳/日志/设备卡），实现 IInstrumentDevice 供模块与
//        设备功能窗口消费。连接握手：
//        1) *IDN? 校验仪器连通性；
//        2) SYSTem:MEA:TRGMODE? 校验触发方式——只有总线（BUS=2）模式才能用
//           总线命令触发测试，非总线时按配置自动下发切换并记日志；
//        3) FETCh:AUTO? 确保「自动返回测试结果」开启（模块据此优先消费自动
//           返回）。
//        心跳探测用 *IDN?（ActiveProbe）；测试流程忙期仪表不响应查询指令，
//        由 TestingState 经 IInstrumentHeartbeatControl 挂起探测（见该文件头）。
//        协议依据：TH9110 使用说明书 VER1.6 第 5 章（RS232 软件联络/指令集）。
//        指令文本不写在本文：统一取 Th9110Commands（拼写口径与该表的文件头注释）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH9110;

/// <summary>TH9110 仪器设备（串口/串口转网口透传，命令-响应交互）。</summary>
public sealed class Th9110Device : HardwareDeviceBase, IInstrumentDevice, IInstrumentHeartbeatControl, IInstrumentCommandSetProvider
{
    /// <summary>握手/短查询超时</summary>
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>心跳探测超时（统一心跳服务另有外层超时，取更短值）</summary>
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(3);

    private readonly Th9110Transport _transport;
    private readonly Th9110ConnectionOptions _options;

    /// <summary>心跳探测挂起引用计数（&gt;0 为挂起；经 Interlocked 维护，见 <see cref="SuppressHeartbeat"/>）</summary>
    private int _heartbeatSuppressCount;

    /// <param name="name">实例名（全局唯一，注册表键组成部分）</param>
    /// <param name="options">连接参数</param>
    public Th9110Device(string name, Th9110ConnectionOptions options)
        : base(name, HardwareDeviceTypes.TH9110, "HSW_PluginTh9110", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = new Th9110Transport(_options.CommandFormat);
        _transport.DataReceived += OnTransportDataReceived;
        _transport.Trace += OnTransportTrace;
    }

    /// <inheritdoc />
    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    /// <inheritdoc />
    public InstrumentCommandSet CommandSet => _options.CommandFormat.CommandSet;

    /// <inheritdoc />
    public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
        => _transport.QueryAsync(command, _options.ResponseTimeout, cancellationToken);

    /// <inheritdoc />
    public Task SendAsync(string command, CancellationToken cancellationToken = default)
        => _transport.SendAsync(command, cancellationToken);

    /// <inheritdoc />
    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        await _transport.OpenAsync(_options, cancellationToken).ConfigureAwait(false);

        // 1) 连通性握手：*IDN? 返回如 Tonghui,TH9110, Ver1.05
        string identity = await _transport.QueryAsync(Th9110Commands.Identity, HandshakeTimeout, cancellationToken).ConfigureAwait(false);
        AppendLog(HardwareLogLevel.Info, $"仪器握手成功：{identity}");

        // 2) 总线触发模式校验（仅 BUS 模式响应总线触发命令；0=手动 1=外部 2=总线）
        string triggerMode =
            (await _transport.QueryAsync(Th9110Commands.TriggerModeQuery, HandshakeTimeout, cancellationToken).ConfigureAwait(false)).Trim();
        if (triggerMode == Th9110Commands.TriggerModeBusValue)
        {
            AppendLog(HardwareLogLevel.Info, "触发方式校验通过：总线（BUS）");
        }
        else if (_options.AutoSetBusTrigger)
        {
            await _transport.SendAsync(Th9110Commands.TriggerModeSetBus, cancellationToken).ConfigureAwait(false);
            AppendLog(
                HardwareLogLevel.Warn,
                $"触发方式为「{DescribeTriggerMode(triggerMode)}」而非总线，已自动切换为总线（BUS）");
        }
        else
        {
            AppendLog(
                HardwareLogLevel.Warn,
                $"触发方式为「{DescribeTriggerMode(triggerMode)}」而非总线，且未启用自动设置——总线触发将无效，请在仪表系统设置中改为「总线」");
        }

        // 3) 确保自动返回测试结果开启（测试结束/每步完成自动回帧，模块优先消费）
        string autoReturn =
            (await _transport.QueryAsync(Th9110Commands.AutoFetchQuery, HandshakeTimeout, cancellationToken).ConfigureAwait(false)).Trim();
        if (IsOff(autoReturn))
        {
            await _transport.SendAsync(Th9110Commands.AutoFetchEnable, cancellationToken).ConfigureAwait(false);
            AppendLog(HardwareLogLevel.Info, "仪器「自动返回测试结果」原为关闭，已自动开启");
        }
        else
        {
            AppendLog(HardwareLogLevel.Info, "仪器「自动返回测试结果」已开启");
        }

        return true;
    }

    /// <inheritdoc />
    protected override async Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        await _transport.CloseAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IDisposable SuppressHeartbeat()
    {
        int prior = Interlocked.Increment(ref _heartbeatSuppressCount);
        if (prior == 0)
        {
            AppendLog(HardwareLogLevel.Info, "心跳探测已挂起（测试流程中仪表不响应探测指令）");
        }
        return new HeartbeatLease(this);
    }

    /// <summary>挂起释放租约：幂等释放，最后一层释放后恢复常规探测</summary>
    private sealed class HeartbeatLease(Th9110Device device) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return; // 同一租约重复释放作废（防计数被减成负数致下次挂起失效）
            }
            if (Interlocked.Decrement(ref device._heartbeatSuppressCount) == 0)
            {
                device.AppendLog(HardwareLogLevel.Info, "心跳探测挂起已解除");
            }
        }
    }

    /// <inheritdoc />
    protected override async Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
    {
        // 测试流程挂起期（G4-TH9110 心跳缺陷）：仪表忙时不响应 *IDN?，探测
        // 必超时会被统一心跳服务误判失联→关串口当场 abort 进行中的测试；
        // 且探测会占传输层单查询等待槽，有把自动返回结果帧误吞成探测响应的
        // 风险 → 挂起期间直接判活，不发任何指令。
        if (Volatile.Read(ref _heartbeatSuppressCount) > 0)
        {
            return true;
        }

        if (State != HardwareConnectionState.Connected)
        {
            return false;
        }

        try
        {
            using CancellationTokenSource probeCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeCts.CancelAfter(HeartbeatTimeout);
            string identity = await _transport.QueryAsync(Th9110Commands.Identity, HeartbeatTimeout, probeCts.Token).ConfigureAwait(false);
            return !string.IsNullOrWhiteSpace(identity);
        }
        catch (OperationCanceledException)
        {
            // 原为静默返 false：心跳掉线无痕迹难排查，补可视化日志（不抛，仍由心跳服务计数）
            AppendLog(HardwareLogLevel.Warn, $"心跳探测超时（{HeartbeatTimeout.TotalSeconds:0.#}s）：*IDN? 未响应");
            return false;
        }
        catch (Exception ex)
        {
            AppendLog(HardwareLogLevel.Warn, $"心跳探测失败：{ex.Message}");
            return false;
        }
    }

    private void OnTransportDataReceived(object? sender, InstrumentDataReceivedEventArgs e)
        => DataReceived?.Invoke(this, e);

    private void OnTransportTrace(object? sender, Th9110TraceEventArgs e)
    {
        string direction = e.Direction == Th9110TraceDirection.Transmit ? "TX" : "RX";
        string text = System.Text.Encoding.ASCII.GetString(e.Data);
        string hex = Convert.ToHexString(e.Data);
        AppendLog(HardwareLogLevel.Info, $"[{direction}] text=\"{Escape(text)}\" hex={hex}");
    }

    private static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace("\0", "\\0", StringComparison.Ordinal);

    /// <summary>触发方式数值 → 中文描述（未知值原样回显）</summary>
    private static string DescribeTriggerMode(string mode) => mode switch
    {
        "0" => "手动",
        "1" => "外部",
        "2" => "总线",
        _ => mode
    };

    /// <summary>判断 ON/OFF 型返回值是否为关闭（OFF/0/空）</summary>
    private static bool IsOff(string value)
        => value.Length == 0
           || value.Equals("OFF", StringComparison.OrdinalIgnoreCase)
           || value == "0"
           || value.Equals("FALSE", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _transport.DataReceived -= OnTransportDataReceived;
            _transport.Trace -= OnTransportTrace;
            _transport.Dispose();
        }
        base.Dispose(disposing);
    }
}
