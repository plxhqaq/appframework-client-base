// ============================================================================
//  文件：ServoPressDevice.cs
//  说明：伺服压机设备（组合式硬件）：继承 HardwareDeviceBase 获得统一生命周期，
//        内层持一个 IServoPressTransport 承担实际通讯（伺服专机即一台 Modbus-RTU 从站）。
//        连接/断开/心跳/配置快照/日志全部转译到内层，
//        使设备主页与统一心跳服务看到的是「一台压机」而非「一个 PLC 客户端」。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;

namespace AppFramework.Hardware.PLC.ServoPress;

/// <summary>
/// 伺服压机设备。类别固定为 <see cref="HardwareCategory.ServoPress"/>：
/// 与 PLC 分组隔离，拥有独立配置段（ServoPressSettings.json）与独立设置页页签。
/// </summary>
public sealed class ServoPressDevice : HardwareDeviceBase, IServoPressDevice
{
    private readonly IServoPressTransport _plc;

    /// <param name="name">实例名（全局唯一，注册表键组成部分）</param>
    /// <param name="typeId">插件类型标识（与 ServoPressInstanceConfig.TypeId 匹配）</param>
    /// <param name="displayTypeKey">类型显示名本地化资源键</param>
    /// <param name="plc">内层通讯传输（已按连接参数构造，未连接）</param>
    /// <param name="parametersJson">设备参数负载（模块编解码，硬件层只搬运）</param>
    public ServoPressDevice(
        string name,
        string typeId,
        string displayTypeKey,
        IServoPressTransport plc,
        string parametersJson)
        : base(name, typeId, displayTypeKey, HardwareCategory.ServoPress)
    {
        ArgumentNullException.ThrowIfNull(plc);

        _plc = plc;
        ParametersJson = parametersJson ?? string.Empty;

        // 内层状态/日志转译：设备主页与调试页只认本设备，不感知内层客户端
        _plc.StateChanged += OnInnerStateChanged;
        _plc.LogAppended += OnInnerLogAppended;
        SetConfigurationSnapshot(_plc.ConfigurationSnapshot);
    }

    /// <inheritdoc />
    public IServoPressTransport Transport => _plc;

    /// <inheritdoc />
    public string ParametersJson { get; set; }

    /// <inheritdoc />
    public override HeartbeatProbeMode ProbeMode => _plc.ProbeMode;

    /// <inheritdoc />
    public override IHardwareAddressProvider? CommAddresses => _plc.CommAddresses;

    /// <inheritdoc />
    protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
        => _plc.ConnectAsync(cancellationToken);

    /// <inheritdoc />
    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
        => _plc.DisconnectAsync(cancellationToken);

    /// <inheritdoc />
    protected override Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
        => _plc.ProbeAliveAsync(cancellationToken);

    /// <summary>内层状态变化 → 同步本设备状态（读写路径自愈重连也能反映到设备卡片）</summary>
    private void OnInnerStateChanged(object? sender, HardwareStateChangedEventArgs e) => SetState(_plc.State);

    /// <summary>内层日志 → 追加到本设备内存日志（前缀标注来源，便于现场排障）</summary>
    private void OnInnerLogAppended(object? sender, HardwareLogEntry entry) => AppendLog(entry.Level, entry.Message);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _plc.StateChanged -= OnInnerStateChanged;
            _plc.LogAppended -= OnInnerLogAppended;
            _plc.Dispose();
        }
        base.Dispose(disposing);
    }
}
