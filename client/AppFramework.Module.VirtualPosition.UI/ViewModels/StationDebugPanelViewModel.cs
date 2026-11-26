// ============================================================================
//  文件：StationDebugPanelViewModel.cs
//  说明：虚位测试设备调试工位卡片 VM（实现宿主契约 IDeviceDebugStationPanel，
//        镜像 TorqueTest 同名卡片并叠加 WS3 改造）。原整页逻辑拆分：跨卡片共享依赖/
//        数据助手下沉到 VirtualPositionDebugPanelContext，本类聚焦单工位卡片——
//        实时数据/通道参数/PLC 手动操作（JOG/轴复位/报警复位/自动手动/光栅/扫码/零点设置）。
//        WS3：危险操作执行前经 EnsureOperationUnlocked 门控——开关启用时弹权限解锁窗，
//        解锁成功后 UnlockGraceSeconds 时间窗内同工位同类操作免再弹（默认 10s）。
//        未连接时操作仅 Growl 提示，不报错不冒泡。
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.VirtualPosition.UI.ViewModels
{
    /// <summary>
    /// 单工位调试卡片：实现 <see cref="IDeviceDebugStationPanel"/>，交宿主统一页聚合。
    /// 采集器名、通道行集合（实时值/系数/清零）、PLC 手动操作命令。
    /// WS3：危险操作执行前经 <see cref="EnsureOperationUnlocked"/> 门控。
    /// </summary>
    public class StationDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel
    {
        /// <summary>点动速度默认值（对齐旧程序调试页）</summary>
        private const float DefaultJogSpeed = 5F;

        /// <summary>点动速度默认输入值（对齐旧程序调试页）</summary>
        private const string DefaultManualSpeedText = "5";

        /// <summary>解锁免弹宽限秒数下界</summary>
        private const int MinUnlockGraceSeconds = 0;

        /// <summary>解锁免弹宽限秒数上界（与软件设置页 OperationUnlockGraceSeconds 钳制区间一致）</summary>
        private const int MaxUnlockGraceSeconds = 3600;

        private readonly VirtualPositionDebugPanelContext _context;
        private string _collectorNameText = string.Empty;
        private string? _bindingSignature;
        private ushort? _autoManualState;
        private ushort? _gratingState;
        private ushort? _scanState;
        private string _autoManualText;
        private string _gratingText;
        private string _scanText;
        private string _manualSpeedText = DefaultManualSpeedText;

        /// <summary>操作类型 → 最近解锁成功时刻（免弹窗口期判定；卡片内会话级）</summary>
        private readonly Dictionary<string, DateTime> _lastUnlockAt = new(StringComparer.Ordinal);

        public StationDebugPanelViewModel(VirtualPositionDebugPanelContext context, string stationName, int stationNumber)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            StationName = stationName;
            StationNumber = stationNumber;

            _autoManualText = LanguageManager.Instance["DD_AutoManual"];
            _gratingText = LanguageManager.Instance["DD_Grating"];
            _scanText = LanguageManager.Instance["DD_Scan"];

            JogPositiveStartCommand = ReactiveCommand.CreateFromTask(StartJogPositiveAsync);
            JogPositiveStopCommand = ReactiveCommand.CreateFromTask(StopJogPositiveAsync);
            JogNegativeStartCommand = ReactiveCommand.CreateFromTask(StartJogNegativeAsync);
            JogNegativeStopCommand = ReactiveCommand.CreateFromTask(StopJogNegativeAsync);
            AxisResetStartCommand = ReactiveCommand.CreateFromTask(StartAxisResetAsync);
            AxisResetStopCommand = ReactiveCommand.CreateFromTask(StopAxisResetAsync);
            AlarmResetCommand = ReactiveCommand.CreateFromTask(AlarmResetAsync);
            ToggleAutoManualCommand = ReactiveCommand.CreateFromTask(ToggleAutoManualAsync);
            ToggleGratingCommand = ReactiveCommand.CreateFromTask(ToggleGratingAsync);
            ToggleScanCommand = ReactiveCommand.CreateFromTask(ToggleScanAsync);
            ZeroPointSetCommand = ReactiveCommand.CreateFromTask(SetZeroPointAsync);
        }

        /// <summary>工位名称（卡片标题，与上下文/配置索引一致）</summary>
        public string StationName { get; }

        /// <summary>工位序号（宿主按此升序排列卡片）</summary>
        public int StationNumber { get; }

        /// <summary>通道调试行集合（按工位绑定通道，绑定变化时重建）</summary>
        public ObservableCollection<ChannelDebugItemViewModel> Channels { get; } = [];

        /// <summary>当前绑定的采集器名称（未绑定为空）</summary>
        public string CollectorNameText
        {
            get => _collectorNameText;
            private set
            {
                if (value == _collectorNameText)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _collectorNameText, value);
            }
        }

        /// <summary>自动/手动按钮文本（1=自动模式、0=手动模式、未知=中性文本）</summary>
        public string AutoManualText
        {
            get => _autoManualText;
            private set => this.RaiseAndSetIfChanged(ref _autoManualText, value);
        }

        /// <summary>光栅屏蔽按钮文本（0=启用、1=屏蔽、未知=中性文本）</summary>
        public string GratingText
        {
            get => _gratingText;
            private set => this.RaiseAndSetIfChanged(ref _gratingText, value);
        }

        /// <summary>扫码屏蔽按钮文本（0=启用、1=屏蔽、未知=中性文本）</summary>
        public string ScanText
        {
            get => _scanText;
            private set => this.RaiseAndSetIfChanged(ref _scanText, value);
        }

        /// <summary>
        /// 点动速度输入（JOG 启动时先写入手动速度寄存器；无效/非正数回退默认值）。
        /// 对应旧程序调试页手动速度设置框（tb_manualspeed_set）。
        /// </summary>
        public string ManualSpeedText
        {
            get => _manualSpeedText;
            set
            {
                this.RaiseAndSetIfChanged(ref _manualSpeedText, value);
                this.RaisePropertyChanged(nameof(ManualSpeedValue));
            }
        }

        /// <summary>
        /// 点动速度数值包装（供 NumericUpDown 绑定）。
        /// getter 用无副作用的纯解析（不能复用 ResolveJogSpeed：那个会弹 Growl 提示）。
        /// </summary>
        public double ManualSpeedValue
        {
            get => TryParseText(_manualSpeedText, out double value) && value > 0 ? value : DefaultJogSpeed;
            set => ManualSpeedText = value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>纯数值解析（当前区域优先，回退不变区域；无提示、无副作用）</summary>
        private static bool TryParseText(string? text, out double value)
        {
            string trimmed = text?.Trim() ?? string.Empty;
            return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        #region PLC 操作命令

        /// <summary>JOG 正转按下（卡片 View MouseDown 转发；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogPositiveStartCommand { get; }

        /// <summary>JOG 正转松开（卡片 View MouseUp 转发；免解锁，停止方向永远放行）</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogPositiveStopCommand { get; }

        /// <summary>JOG 反转按下（卡片 View MouseDown 转发；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogNegativeStartCommand { get; }

        /// <summary>JOG 反转松开（卡片 View MouseUp 转发；免解锁）</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogNegativeStopCommand { get; }

        /// <summary>轴复位按下（卡片 View MouseDown 转发；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AxisResetStartCommand { get; }

        /// <summary>轴复位松开（卡片 View MouseUp 转发；免解锁）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AxisResetStopCommand { get; }

        /// <summary>报警复位（脉冲触发；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AlarmResetCommand { get; }

        /// <summary>自动/手动切换（按钮文本随结果刷新；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleAutoManualCommand { get; }

        /// <summary>光栅屏蔽切换（按钮文本随结果刷新；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleGratingCommand { get; }

        /// <summary>扫码屏蔽切换（按钮文本随结果刷新；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleScanCommand { get; }

        /// <summary>零点设置（当前位置写入零点设置寄存器；解锁门控）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ZeroPointSetCommand { get; }

        #endregion

        /// <summary>服务上下文（通道行访问配置与清零服务）</summary>
        internal VirtualPositionDebugPanelContext Context => _context;

        /// <summary>
        /// 操作解锁门控（WS3）：开关关闭直接放行；免弹宽限期内放行；
        /// 否则弹权限解锁窗（阻塞），解锁成功记录时刻并放行，取消/失败拒绝操作。
        /// 开关即软件设置页的“启用调试操作权限解锁弹窗”（<see cref="SoftwareSettings.EnableUnlockDialogOnOperation"/>），
        /// 全站调试解锁弹窗共用该开关（<see cref="NotificationManager.OperationUnlock"/> 里还会再读一次作统一生效口）。
        /// 在命令执行入口前调用，未通过则不下发 PLC。
        /// </summary>
        /// <param name="opKey">操作类型键（同工位同类操作共享免弹窗口期）</param>
        private bool EnsureOperationUnlocked(string opKey)
        {
            // PLC 未连接时直接弹「未连接」警告并拒绝，行为对齐扭力测试：连接检查早于解锁弹窗，
            // 不在未连接时先弹权限解锁窗、再去尝试写 PLC。
            VirtualPositionContext? stationContext = _context.GetVirtualPositionContext(StationName);
            if (stationContext is null)
            {
                return false;
            }

            if (!stationContext.PlcClient.IsConnected)
            {
                AppMessage.Warning(LanguageManager.Instance["DD_PlcNotConnected"]);
                return false;
            }

            SoftwareSettings settings = _context.ReadSoftwareSettings();
            if (!settings.EnableUnlockDialogOnOperation)
            {
                return true;
            }

            // 免弹宽限直读软件设置（虚位调试页不再单独提供该输入框，避免与软件设置页重复）
            int graceSeconds = Math.Clamp(settings.OperationUnlockGraceSeconds, MinUnlockGraceSeconds, MaxUnlockGraceSeconds);
            if (_lastUnlockAt.TryGetValue(opKey, out DateTime lastUnlock)
                && (DateTime.Now - lastUnlock).TotalSeconds <= graceSeconds)
            {
                // 解锁一次后宽限时间窗内免再弹
                return true;
            }

            string title = string.Format(LanguageManager.Instance["DD_OperationUnlockTitle"], StationName);
            string message = LanguageManager.Instance["DD_OperationUnlockHint"];
            CenteredNoticeResult result = NotificationManager.OperationUnlock($"OP_UNLOCK|{StationName}|{opKey}", title, message);
            if (result == CenteredNoticeResult.Ok)
            {
                _lastUnlockAt[opKey] = DateTime.Now;
                return true;
            }

            return false;
        }

        /// <summary>初始化 PLC 状态按钮文本（卡片首帧，宿主经接口调用；未连接/读失败保持中性文本）</summary>
        public async Task InitializeAsync()
        {
            VirtualPositionContext? context = _context.GetVirtualPositionContext(StationName);
            if (context is null || !context.PlcClient.IsConnected)
            {
                return;
            }

            try
            {
                _autoManualState = await context.PlcClient
                    .ReadAsync<ushort>(context.Addresses.AutoSwitchAddr).ConfigureAwait(true);
            }
            catch
            {
                // 保持未知（中性文本）
            }

            try
            {
                _gratingState = await context.PlcClient
                    .ReadAsync<ushort>(context.Addresses.GratingShieldingAddr).ConfigureAwait(true);
            }
            catch
            {
                // 保持未知（中性文本）
            }

            try
            {
                _scanState = await context.PlcClient
                    .ReadAsync<ushort>(context.Addresses.ScanShieldingAddr).ConfigureAwait(true);
            }
            catch
            {
                // 保持未知（中性文本）
            }

            RefreshTexts();
        }

        /// <summary>按缓存的 PLC 状态刷新按钮文本（状态变化/语言切换时调用）</summary>
        public void RefreshTexts()
        {
            AutoManualText = _autoManualState switch
            {
                1 => LanguageManager.Instance["DD_AutoMode"],
                0 => LanguageManager.Instance["DD_ManualMode"],
                _ => LanguageManager.Instance["DD_AutoManual"]
            };
            GratingText = _gratingState switch
            {
                0 => LanguageManager.Instance["DD_GratingEnabled"],
                1 => LanguageManager.Instance["DD_GratingShielded"],
                _ => LanguageManager.Instance["DD_Grating"]
            };
            ScanText = _scanState switch
            {
                0 => LanguageManager.Instance["DD_ScanEnabled"],
                1 => LanguageManager.Instance["DD_ScanShielded"],
                _ => LanguageManager.Instance["DD_Scan"]
            };
        }

        /// <summary>
        /// 限流刷新（宿主 200ms 调用）：绑定签名变化时重建通道行；
        /// 读快照更新各通道实时值与显示名（无数据/未连接显示 --）。
        /// </summary>
        public void RefreshRealtime()
        {
            VirtualPositionContext? context = _context.GetVirtualPositionContext(StationName);
            string? collectorName = context?.BoundCollectorName;
            IReadOnlyList<string> channels = context?.BoundChannels ?? [];

            CollectorNameText = collectorName ?? string.Empty;

            string signature = $"{collectorName}|{string.Join(",", channels)}";
            if (!string.Equals(signature, _bindingSignature, StringComparison.Ordinal))
            {
                _bindingSignature = signature;
                RebuildChannels(collectorName, channels);
            }

            if (collectorName is null || channels.Count == 0)
            {
                foreach (ChannelDebugItemViewModel item in Channels)
                {
                    item.UpdateRealtime(null);
                }

                return;
            }

            ChannelFrame? frame = _context.ReadRealtimeSnapshot(collectorName, channels);
            double[]? latest = frame is { Samples.Length: > 0 } ? frame.Samples[^1] : null;
            for (int i = 0; i < Channels.Count; i++)
            {
                ChannelDebugItemViewModel item = Channels[i];
                item.DisplayName = _context.ResolveChannelDisplayName(collectorName, item.ChannelId);
                // 单位可热改（硬件设置页保存后无需重启）：每轮刷新重读覆盖值
                item.RefreshUnit();
                item.UpdateRealtime(latest is not null && i < latest.Length ? latest[i] : null);
            }
        }

        /// <summary>按绑定通道重建通道行（系数/清零值初值自配置读取）</summary>
        private void RebuildChannels(string? collectorName, IReadOnlyList<string> channels)
        {
            Channels.Clear();
            if (collectorName is null)
            {
                return;
            }

            foreach (string channelId in channels)
            {
                Channels.Add(new ChannelDebugItemViewModel(this, collectorName, channelId));
            }
        }

        /// <summary>获取工位上下文并校验 PLC 连接（未连接 Growl 提示并返回 null）</summary>
        private VirtualPositionContext? GetConnectedContext()
        {
            VirtualPositionContext? context = _context.GetVirtualPositionContext(StationName);
            if (context is null)
            {
                return null;
            }

            if (!context.PlcClient.IsConnected)
            {
                AppMessage.Warning(LanguageManager.Instance["DD_PlcNotConnected"]);
                return null;
            }

            return context;
        }

        /// <summary>执行 PLC 操作（异常 Growl 提示，不冒泡全局）</summary>
        private async Task ExecutePlcAsync(Func<VirtualPositionContext, CancellationToken, Task> operation)
        {
            VirtualPositionContext? context = GetConnectedContext();
            if (context is null)
            {
                return;
            }

            try
            {
                await operation(context, CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppMessage.Error(ex.Message);
            }
        }

        /// <summary>执行返回新状态的 PLC 切换操作（成功后回调更新按钮文本）</summary>
        private async Task ExecutePlcAsync(Func<VirtualPositionContext, CancellationToken, Task<ushort>> operation,
            Action<ushort> onState)
        {
            VirtualPositionContext? context = GetConnectedContext();
            if (context is null)
            {
                return;
            }

            try
            {
                ushort state = await operation(context, CancellationToken.None).ConfigureAwait(true);
                onState(state);
                RefreshTexts();
            }
            catch (Exception ex)
            {
                AppMessage.Error(ex.Message);
            }
        }

        /// <summary>解析点动速度（无效或非正数提示并回退默认值）</summary>
        private float ResolveJogSpeed()
        {
            string text = _manualSpeedText?.Trim() ?? string.Empty;
            if ((float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out float speed)
                 || float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out speed))
                && speed > 0)
            {
                return speed;
            }

            AppMessage.Warning(LanguageManager.Instance["DD_InputInvalid"]);
            return DefaultJogSpeed;
        }

        private Task StartJogPositiveAsync()
            => EnsureOperationUnlocked("JogPos")
                ? ExecutePlcAsync((c, ct) => c.PlcClient.StartJogAsync(
                    c.Addresses.ManualSpeedAddr, c.Addresses.JogPosAddr, ResolveJogSpeed(), ct))
                : Task.CompletedTask;

        private Task StopJogPositiveAsync()
            => ExecutePlcAsync((c, ct) => c.PlcClient.StopJogAsync(c.Addresses.JogPosAddr, ct));

        private Task StartJogNegativeAsync()
            => EnsureOperationUnlocked("JogNeg")
                ? ExecutePlcAsync((c, ct) => c.PlcClient.StartJogAsync(
                    c.Addresses.ManualSpeedAddr, c.Addresses.JogNegAddr, ResolveJogSpeed(), ct))
                : Task.CompletedTask;

        private Task StopJogNegativeAsync()
            => ExecutePlcAsync((c, ct) => c.PlcClient.StopJogAsync(c.Addresses.JogNegAddr, ct));

        private Task StartAxisResetAsync()
            => EnsureOperationUnlocked("AxisReset")
                ? ExecutePlcAsync((c, ct) => c.PlcClient.SetAxisResetAsync(c.Addresses.AxisResetAddr, true, ct))
                : Task.CompletedTask;

        private Task StopAxisResetAsync()
            => ExecutePlcAsync((c, ct) => c.PlcClient.SetAxisResetAsync(c.Addresses.AxisResetAddr, false, ct));

        private Task AlarmResetAsync()
            => EnsureOperationUnlocked("AlarmReset")
                ? ExecutePlcAsync((c, ct) => c.PlcClient.ResetAlarmAsync(c.Addresses.FaultSilencingAddr, ct))
                : Task.CompletedTask;

        private Task ToggleAutoManualAsync()
            => EnsureOperationUnlocked("AutoManual")
                ? ExecutePlcAsync(
                    (c, ct) => c.PlcClient.ToggleAutoManualAsync(c.Addresses.AutoSwitchAddr, ct),
                    state => _autoManualState = state)
                : Task.CompletedTask;

        private Task ToggleGratingAsync()
            => EnsureOperationUnlocked("Grating")
                ? ExecutePlcAsync(
                    (c, ct) => c.PlcClient.ToggleShieldingAsync(c.Addresses.GratingShieldingAddr, ct),
                    state => _gratingState = state)
                : Task.CompletedTask;

        private Task ToggleScanAsync()
            => EnsureOperationUnlocked("Scan")
                ? ExecutePlcAsync(
                    (c, ct) => c.PlcClient.ToggleShieldingAsync(c.Addresses.ScanShieldingAddr, ct),
                    state => _scanState = state)
                : Task.CompletedTask;

        private Task SetZeroPointAsync()
            => EnsureOperationUnlocked("ZeroPoint")
                ? ExecutePlcAsync((c, ct) => c.PlcClient.SetZeroPointAsync(
                    c.Addresses.NowPositionAddr, c.Addresses.ZeroPointSetAddr, ct))
                : Task.CompletedTask;
    }

    /// <summary>
    /// 单通道调试行：显示名、换算系数与软件清零值输入、实时值，
    /// 硬件清零/软件清零/自动清零/系数提交命令。
    /// </summary>
    public class ChannelDebugItemViewModel : ViewModelBase
    {
        /// <summary>无数据占位文本</summary>
        private const string NoDataText = "--";

        private readonly StationDebugPanelViewModel _panel;
        private readonly string _collectorName;
        private readonly string? _defaultUnit;
        private string _displayName;
        private string _coefficientText;
        private string _softwareZeroText;
        private string _unitSuffix;
        private double? _lastValue;
        private string _realtimeValueText = NoDataText;

        internal ChannelDebugItemViewModel(StationDebugPanelViewModel panel, string collectorName, string channelId)
        {
            _panel = panel ?? throw new ArgumentNullException(nameof(panel));
            _collectorName = collectorName;
            ChannelId = channelId;
            _displayName = _panel.Context.ResolveChannelDisplayName(collectorName, channelId);
            _coefficientText = FormatNumber(_panel.Context.ReadCoefficient(_panel.StationName, channelId));
            _softwareZeroText = FormatNumber(_panel.Context.ReadSoftwareZero(_panel.StationName, channelId));
            // 实时值显示单位后缀：按采集器→通道取已配置覆盖，未配置回退插件默认（纯只读；编辑统一在硬件设置采集器页）。
            // 插件默认单位在建行时确定（采集器类型变化会重建行），用户覆盖由 RefreshUnit 每轮刷新重读——
            // 硬件设置页改单位保存后无需重启即生效。
            _defaultUnit = _panel.Context.ResolveDefaultUnit(collectorName, channelId);
            _unitSuffix = BuildUnitSuffix(_panel.Context.ReadDisplayUnit(collectorName, channelId) ?? _defaultUnit);

            ApplyCoefficientCommand = ReactiveCommand.CreateFromTask(ApplyCoefficientAsync);
            HardwareZeroCommand = ReactiveCommand.CreateFromTask(HardwareZeroAsync);
            SoftwareZeroCommand = ReactiveCommand.CreateFromTask(SoftwareZeroAsync);
            AutoZeroCommand = ReactiveCommand.CreateFromTask(AutoZeroAsync);
        }

        /// <summary>通道 Id（配置持久化键）</summary>
        public string ChannelId { get; }

        /// <summary>通道显示名（自定义名优先，本地化默认名兜底；随刷新周期更新）</summary>
        public string DisplayName
        {
            get => _displayName;
            set
            {
                if (value == _displayName)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _displayName, value);
            }
        }

        /// <summary>换算系数输入（提交后落盘并刷新运行时换算表）</summary>
        public string CoefficientText
        {
            get => _coefficientText;
            set
            {
                this.RaiseAndSetIfChanged(ref _coefficientText, value);
                // 文本是唯一事实源，直接改文本（提交回退、配置回填）时同步通知数值包装属性，驱动 NumericUpDown 回显
                this.RaisePropertyChanged(nameof(CoefficientValue));
            }
        }

        /// <summary>换算系数数值包装（供 NumericUpDown 绑定；解析失败读 0，写回仍走 FormatNumber）</summary>
        public double CoefficientValue
        {
            get => TryParseNumber(CoefficientText, out double value) ? value : 0;
            set => CoefficientText = FormatNumber(value);
        }

        /// <summary>软件清零值输入（硬件清零/软件清零操作后回填最新值）</summary>
        public string SoftwareZeroText
        {
            get => _softwareZeroText;
            set
            {
                this.RaiseAndSetIfChanged(ref _softwareZeroText, value);
                this.RaisePropertyChanged(nameof(SoftwareZeroValue));
            }
        }

        /// <summary>软件清零值数值包装（供 NumericUpDown 绑定）</summary>
        public double SoftwareZeroValue
        {
            get => TryParseNumber(SoftwareZeroText, out double value) ? value : 0;
            set => SoftwareZeroText = FormatNumber(value);
        }

        /// <summary>实时值文本（快照已为换算后物理值；无数据显示 --）</summary>
        public string RealtimeValueText
        {
            get => _realtimeValueText;
            private set
            {
                if (value == _realtimeValueText)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _realtimeValueText, value);
            }
        }

        /// <summary>提交换算系数（输入框 LostFocus/Enter 触发）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ApplyCoefficientCommand { get; }

        /// <summary>硬件清零（插件不支持时服务自动回退软件清零）</summary>
        public ReactiveCommand<RxVoid, RxVoid> HardwareZeroCommand { get; }

        /// <summary>软件清零（按输入框当前值写入）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SoftwareZeroCommand { get; }

        /// <summary>自动清零（读当前显示值并补偿软件清零值，使显示归零）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AutoZeroCommand { get; }

        /// <summary>更新实时值显示（null 显示 --；有值时拼接当前显示单位）</summary>
        internal void UpdateRealtime(double? value)
        {
            _lastValue = value;
            ApplyRealtimeText();
        }

        /// <summary>
        /// 按最新配置刷新显示单位后缀：单位可在硬件设置页热改并落盘，
        /// 经宿主 200ms 刷新周期调用后无需重启即生效（后缀变化时按最近一次实时值重排文本）。
        /// </summary>
        internal void RefreshUnit()
        {
            string suffix = BuildUnitSuffix(
                _panel.Context.ReadDisplayUnit(_collectorName, ChannelId) ?? _defaultUnit);
            if (string.Equals(suffix, _unitSuffix, StringComparison.Ordinal))
            {
                return;
            }

            _unitSuffix = suffix;
            ApplyRealtimeText();
        }

        /// <summary>按最近一次实时值与当前单位后缀重排显示文本</summary>
        private void ApplyRealtimeText()
            => RealtimeValueText = _lastValue.HasValue
                ? $"{FormatNumber(_lastValue.Value)}{_unitSuffix}"
                : NoDataText;

        /// <summary>单位后缀拼装（空白单位不留后缀）</summary>
        private static string BuildUnitSuffix(string? unit)
        {
            string trimmed = unit?.Trim() ?? string.Empty;
            return trimmed.Length == 0 ? string.Empty : " " + trimmed;
        }

        /// <summary>提交换算系数：解析失败提示并回退配置文件当前值</summary>
        private async Task ApplyCoefficientAsync()
        {
            if (!TryParseNumber(CoefficientText, out double value))
            {
                AppMessage.Warning(LanguageManager.Instance["DD_InputInvalid"]);
                CoefficientText = FormatNumber(_panel.Context.ReadCoefficient(_panel.StationName, ChannelId));
                return;
            }

            try
            {
                await _panel.Context.SubmitCoefficientAsync(_panel.StationName, ChannelId, value).ConfigureAwait(true);
                CoefficientText = FormatNumber(value);
            }
            catch (Exception ex)
            {
                AppMessage.Error(ex.Message);
            }
        }

        /// <summary>硬件清零：按结果提示（不支持自动回退软件清零，显示补偿值）</summary>
        private async Task HardwareZeroAsync()
        {
            ChannelZeroResult result;
            try
            {
                result = await _panel.Context.ZeroService
                    .RequestZeroAsync(_panel.StationName, ChannelId).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppMessage.Error(ex.Message);
                return;
            }

            HandleZeroResult(result);
        }

        /// <summary>软件清零：解析输入值写入（未连接仅提示，不写配置）</summary>
        private async Task SoftwareZeroAsync()
        {
            if (!TryParseNumber(SoftwareZeroText, out double value))
            {
                AppMessage.Warning(LanguageManager.Instance["DD_InputInvalid"]);
                SoftwareZeroText = FormatNumber(_panel.Context.ReadSoftwareZero(_panel.StationName, ChannelId));
                return;
            }

            ChannelZeroResult result;
            try
            {
                result = await _panel.Context.ZeroService
                    .SetSoftwareZeroAsync(_panel.StationName, ChannelId, value).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppMessage.Error(ex.Message);
                return;
            }

            HandleZeroResult(result);
        }

        /// <summary>自动清零：服务端读当前显示值算补偿值（不取输入框），结果回填输入框并刷新换算表</summary>
        private async Task AutoZeroAsync()
        {
            ChannelZeroResult result;
            try
            {
                result = await _panel.Context.ZeroService
                    .RequestAutoZeroAsync(_panel.StationName, ChannelId).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppMessage.Error(ex.Message);
                return;
            }

            HandleZeroResult(result);
        }

        /// <summary>按清零结果提示并回填软件清零值，随后刷新运行时换算表</summary>
        private void HandleZeroResult(ChannelZeroResult result)
        {
            switch (result.Outcome)
            {
                case ChannelZeroOutcome.NotConnected:
                    AppMessage.Warning(LanguageManager.Instance["DD_DeviceNotConnected"]);
                    break;
                case ChannelZeroOutcome.HardwareZeroed:
                    SoftwareZeroText = FormatNumber(result.SoftwareZeroValue);
                    AppMessage.Info(LanguageManager.Instance["DD_ZeroHardwareDone"]);
                    break;
                case ChannelZeroOutcome.SoftwareFallback:
                    SoftwareZeroText = FormatNumber(result.SoftwareZeroValue);
                    AppMessage.Info(string.Format(
                        LanguageManager.Instance["DD_ZeroSoftwareFallback"], FormatNumber(result.SoftwareZeroValue)));
                    break;
                case ChannelZeroOutcome.SoftwareAutoZeroed:
                    SoftwareZeroText = FormatNumber(result.SoftwareZeroValue);
                    AppMessage.Success(string.Format(
                        LanguageManager.Instance["DD_AutoZeroDone"], FormatNumber(result.SoftwareZeroValue)));
                    break;
                case ChannelZeroOutcome.SoftwareWritten:
                    SoftwareZeroText = FormatNumber(result.SoftwareZeroValue);
                    AppMessage.Success(LanguageManager.Instance["DD_SoftwareZeroUpdated"]);
                    break;
                case ChannelZeroOutcome.Failed:
                    AppMessage.Warning(result.Message ?? LanguageManager.Instance["DD_NoData"]);
                    break;
            }

            _panel.Context.ApplyChannelScaling();
        }

        /// <summary>数值格式化（最多 5 位小数，去尾随零；系数/软件清零/实时值共用，支持负数）</summary>
        private static string FormatNumber(double value)
            => value.ToString("0.#####", CultureInfo.InvariantCulture);

        /// <summary>数值解析（当前区域优先，回退不变区域；容忍首尾空白）</summary>
        private static bool TryParseNumber(string? text, out double value)
        {
            string trimmed = text?.Trim() ?? string.Empty;
            return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
