// ============================================================================
//  文件：ScanDeviceBase.cs
//  说明：扫码枪设备基类。包装 ScanUtils 的公共连接模板（构造 → 订阅事件 →
//        Start；断开 → 退订释放），并将 DataReceived/ErrorOccurred 转为
//        条码已清洗的 ScanDataReceivedEventArgs + 内存日志。
//        子类仅需实现 CreateScannerCore 提供具体连接方式的底层实例。
//        内存日志缓冲服务设备主页，实际落盘仍调用 AppLogger。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Scan.Abstractions
{
    /// <summary>
    /// 扫码枪设备基类（基于统一硬件抽象）。
    /// 子类实现 <see cref="CreateScannerCore"/> 提供具体连接方式的底层实例。
    /// </summary>
    public abstract class ScanDeviceBase : HardwareDeviceBase, IScanClient
    {
        private readonly object _scannerLock = new();
        private ScanUtils? _scanner;

        /// <param name="name">实例名（全局唯一）</param>
        /// <param name="typeId">插件类型标识</param>
        /// <param name="displayTypeKey">类型显示名本地化资源键</param>
        protected ScanDeviceBase(string name, string typeId, string displayTypeKey)
            : base(name, typeId, displayTypeKey, HardwareCategory.Scanner)
        {
        }

        /// <inheritdoc />
        public event EventHandler<ScanDataReceivedEventArgs>? DataReceived;

        /// <summary>扫码枪为被动接收设备，无空闲期协议级探活手段，不参与心跳判死（防误断）</summary>
        public override HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.None;

        /// <inheritdoc />
        /// <remarks>串口/网口枪可下发触发指令；USB 键盘仿真枪重写为 false。</remarks>
        public virtual bool SupportsAutoScan => true;

        /// <inheritdoc />
        public void SendCommand(string command)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(command);

            ScanUtils? scanner;
            lock (_scannerLock)
            {
                scanner = _scanner;
            }

            // 未连接（底层实例未创建）静默忽略
            if (scanner is null)
            {
                return;
            }

            try
            {
                scanner.Send(command);
            }
            catch (Exception ex)
            {
                AppendLog(HardwareLogLevel.Warn, $"触发指令发送失败：{ex.Message}");
                AppLogger.Error($"扫码枪 {Name} 触发指令发送失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>创建底层 <see cref="ScanUtils"/> 实例（按连接方式构造，不启动）</summary>
        protected abstract ScanUtils CreateScannerCore();

        /// <summary>连接核心逻辑：构造底层实例 → 订阅事件 → 异步启动（网口客户端等待真实握手结果；状态由基类模板维护）</summary>
        protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
        {
            ScanUtils? scanner = null;
            try
            {
                scanner = CreateScannerCore();
                scanner.DataReceived += OnScannerDataReceived;
                scanner.ErrorOccurred += OnScannerErrorOccurred;
                // 网口客户端：真实 TCP 连接（带超时）失败/超时会抛出 → 走 catch 判失败；服务器/串口/USB 建立监听/打开后即返回
                await scanner.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (scanner is not null)
                {
                    scanner.DataReceived -= OnScannerDataReceived;
                    scanner.ErrorOccurred -= OnScannerErrorOccurred;
                    try
                    {
                        scanner.Dispose();
                    }
                    catch
                    {
                        // 释放失败忽略（ScanUtils.Dispose 内部已兜底）
                    }
                }
                AppendLog(HardwareLogLevel.Error, $"扫码枪启动失败：{ex.Message}");
                AppLogger.Error($"扫码枪启动失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
                return false;
            }

            lock (_scannerLock)
            {
                _scanner = scanner;
            }
            AppendLog(HardwareLogLevel.Info, $"扫码枪已启动（{scanner.ScannerType}）");
            AppLogger.Info($"扫码枪已启动（{scanner.ScannerType}）", "Scanner", category: LogCategory.Device);
            return true;
        }

        /// <summary>断开核心逻辑：退订事件并释放底层实例（幂等）</summary>
        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
        {
            ScanUtils? scanner;
            lock (_scannerLock)
            {
                scanner = _scanner;
                _scanner = null;
            }

            if (scanner is not null)
            {
                scanner.DataReceived -= OnScannerDataReceived;
                scanner.ErrorOccurred -= OnScannerErrorOccurred;
                try
                {
                    scanner.Dispose();
                }
                catch
                {
                    // 释放失败忽略（ScanUtils.Dispose 内部已兜底）
                }
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    OnDisconnectCoreAsync(CancellationToken.None).GetAwaiter().GetResult();
                }
                catch
                {
                    // 释放失败忽略
                }
            }
            base.Dispose(disposing);
        }

        /// <summary>扫码数据回调：清洗条码（去回车换行空白、过滤 NoRead 空码）后触发 DataReceived</summary>
        private void OnScannerDataReceived(object sender, ScanReceiveData e)
        {
            try
            {
                string barcode = (e.ASCIIStringData ?? string.Empty).Replace("\r", "").Replace("\n", "").Trim();
                if (barcode.Length == 0 || barcode.Equals("NoRead", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                DataReceived?.Invoke(this, new ScanDataReceivedEventArgs(barcode));
            }
            catch (Exception ex)
            {
                AppendLog(HardwareLogLevel.Warn, $"扫码数据处理失败：{ex.Message}");
                AppLogger.Error($"扫码枪数据处理失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>扫码枪错误回调：记录日志（网口链路层断开时收敛设备状态，断线重连由人工/重连服务处理）</summary>
        private void OnScannerErrorOccurred(object sender, ScanErrorMessage e)
        {
            AppendLog(HardwareLogLevel.Error, $"扫码枪返回错误：{e.Message}");
            AppLogger.Error($"扫码枪返回错误：{e.Message}", e.Exception, "Scanner", category: LogCategory.Device);

            // 网口枪链路层错误：底层连接标志已落下时收敛为异常状态（手动断开时 _scanner 已置空，不误报）
            ScanUtils? scanner;
            lock (_scannerLock)
            {
                scanner = _scanner;
            }
            if (scanner is not null && !scanner.IsConnect)
            {
                SetState(HardwareConnectionState.Error);
            }
        }
    }
}
