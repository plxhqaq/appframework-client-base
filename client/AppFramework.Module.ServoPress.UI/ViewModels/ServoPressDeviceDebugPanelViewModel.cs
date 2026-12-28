// ============================================================================
//  文件：ServoPressDeviceDebugPanelViewModel.cs
//  说明：伺服压机设备调试工位卡片 ViewModel（实现宿主契约 IDeviceDebugStationPanel）。
//        页面职责："显示各读取信息 + 各种手动按钮"，布局照扭力调试页做成卡片墙：
//        · 卡片 A 实时数据：12 格读数（连接/状态/步序/压力/位置/速度/电压/光栅/
//          使能/当前故障/历史故障/IO），200ms 刷新，record 指纹相等则整轮跳过；
//        · 卡片 B 手动操作：伺服使能/报警清除/复位回原/手自动切换/正负点动/
//          零点标定/零漂校正（主页已不再暴露这些能力）；
//        · 卡片 C 单步触发：步号 + 脉冲触发（从主页迁入）；
//        · 卡片 D 寄存器读写：地址 + 类型（Int16/Int32）+ 读/写——经工位上下文已装
//          PlcAccessGuard 的客户端访问，模块地址表外的地址默认放行（现场排查入口）；
//        · 卡片 E 响应回显（固定行数，超出移除最旧）。
// ============================================================================

using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>
    /// 单工位伺服压机调试卡片：PLC 状态 + 手动按钮组 + 寄存器读写 + 响应回显。
    /// </summary>
    public sealed class ServoPressDeviceDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel
    {
        /// <summary>响应回显最大保留行数（超出移除最旧，防长时间累积）</summary>
        private const int MaxLogLines = 200;

        private readonly ServoPressContext _context;

        /// <summary>
        /// 上一轮实时数据指纹（record 值相等，零字符串分配）。
        /// 刻意不包含 SampledAt：采样时刻每轮必变，算进去会让比较永远不相等。
        /// </summary>
        private ServoPressRealtimeKey _lastKey;

        private string _connectionText = string.Empty;
        private int _triggerStepNumber = 1;
        private int _jogSpeedValue;
        private string _debugAddress = ServoPressPlcAddresses.ServoState;
        private int _debugValueTypeIndex;
        private string _debugReadValue = "—";

        #region 卡片 A 实时数据项（字段持有便于按名刷新，集合只作界面数据源）

        private readonly ServoPressDebugItemViewModel _itemConnection = new("SP_Fig_Plc");
        private readonly ServoPressDebugItemViewModel _itemState = new("SP_Fig_State");
        private readonly ServoPressDebugItemViewModel _itemStep = new("SP_Fig_Step");
        private readonly ServoPressDebugItemViewModel _itemPressure = new("SP_Fig_CurrentPressure");
        private readonly ServoPressDebugItemViewModel _itemPosition = new("SP_Fig_CurrentPosition");
        private readonly ServoPressDebugItemViewModel _itemSpeed = new("SP_Fig_Speed");
        private readonly ServoPressDebugItemViewModel _itemVoltage = new("SP_Fig_Voltage");
        private readonly ServoPressDebugItemViewModel _itemRasterPulse = new("SP_Fig_RasterPulse");
        private readonly ServoPressDebugItemViewModel _itemServoEnable = new("SP_Fig_ServoEnable");
        private readonly ServoPressDebugItemViewModel _itemFault = new("SP_Fig_Fault");
        private readonly ServoPressDebugItemViewModel _itemHistoryFault = new("SP_Fig_HistoryFault");
        private readonly ServoPressDebugItemViewModel _itemIo = new("SP_Fig_Io");

        #endregion

        /// <param name="context">本工位上下文（PLC 经其已装权限表的网关读取）</param>
        public ServoPressDeviceDebugPanelViewModel(ServoPressContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));

            ServoEnableCommand = ReactiveCommand.CreateFromTask(ServoEnableAsync);
            ResetAlarmCommand = ReactiveCommand.CreateFromTask(ResetAlarmAsync);
            HomeReturnCommand = ReactiveCommand.CreateFromTask(HomeReturnAsync);
            ToggleAutoManualCommand = ReactiveCommand.CreateFromTask(ToggleAutoManualAsync);
            JogForwardStartCommand = ReactiveCommand.CreateFromTask(() => StartJogAsync(positive: true));
            JogForwardStopCommand = ReactiveCommand.CreateFromTask(() => StopJogAsync(positive: true));
            JogBackwardStartCommand = ReactiveCommand.CreateFromTask(() => StartJogAsync(positive: false));
            JogBackwardStopCommand = ReactiveCommand.CreateFromTask(() => StopJogAsync(positive: false));
            ZeroPointCommand = ReactiveCommand.CreateFromTask(() => ExecuteAsync(
                "原点标定", plc => ServoPressCommandExecutor.OriginCalibrationAsync(plc, _context.StationSection)));
            ZeroDriftCommand = ReactiveCommand.CreateFromTask(() => ExecuteAsync(
                "零漂校正", plc => ServoPressCommandExecutor.ZeroDriftCorrectionAsync(plc, _context.StationSection)));
            TriggerStepCommand = ReactiveCommand.CreateFromTask(() => ExecuteAsync(
                $"单步触发({TriggerStepNumber})",
                plc => ServoPressCommandExecutor.TriggerStepAsync(plc, _context.StationSection, TriggerStepNumber)));
            ReadRegisterCommand = ReactiveCommand.CreateFromTask(ReadRegisterAsync);
            WriteRegisterCommand = ReactiveCommand.CreateFromTask(WriteRegisterAsync);
            ClearLogCommand = ReactiveCommand.Create(ClearLog);

            RealtimeItems =
            [
                _itemConnection,
                _itemState,
                _itemStep,
                _itemPressure,
                _itemPosition,
                _itemSpeed,
                _itemVoltage,
                _itemRasterPulse,
                _itemServoEnable,
                _itemFault,
                _itemHistoryFault,
                _itemIo,
            ];
            _jogSpeedValue = context.StationSection.GetPressInt("G0-41");

            RefreshRealtime();
        }

        /// <inheritdoc />
        public string StationName => _context.StationName;

        /// <inheritdoc />
        public int StationNumber => _context.StationNumber;

        #region 实时状态（卡片 A：12 格读数）

        /// <summary>卡片 A 的 12 格读数（固定顺序，界面按 UniformGrid 3 列排布）</summary>
        public IReadOnlyList<ServoPressDebugItemViewModel> RealtimeItems { get; }

        /// <summary>PLC 连接状态文本（标题行徽标：名称 + 已连接/未连接）</summary>
        public string ConnectionText
        {
            get => _connectionText;
            private set => this.RaiseAndSetIfChanged(ref _connectionText, value);
        }

        /// <inheritdoc />
        /// <remarks>宿主 200ms 调用；指纹（排除 SampledAt）不变则整轮跳过，不产生任何属性通知。</remarks>
        public void RefreshRealtime()
        {
            ServoPressSnapshot snapshot = _context.LatestSnapshot;
            ServoPressStationSection station = _context.StationSection;
            ServoPressUnitConverter converter = station.UnitConverter;
            string unit = converter.UnitName;
            string connection = _context.Transport is { } plc
                ? $"{plc.Name} · {(plc.IsConnected ? LanguageManager.Instance["SP_Connected"] : LanguageManager.Instance["SP_PlcNotConnected"])}"
                : LanguageManager.Instance["SP_PlcNotBound"];

            ServoPressRealtimeKey key = new(
                connection,
                snapshot.HasData,
                snapshot.State,
                snapshot.CurrentStep,
                Math.Round(snapshot.PressureKg, 2),
                Math.Round(snapshot.PositionMm, 3),
                Math.Round(snapshot.SpeedMmPerSec, 2),
                snapshot.VoltageMv,
                snapshot.EnableState,
                snapshot.NgCode,
                snapshot.HistoryFaultCode,
                snapshot.InputPortBits,
                snapshot.OutputPortBits,
                snapshot.IsReady,
                _context.TriggerStatusText);

            if (key == _lastKey)
            {
                return;
            }

            _lastKey = key;

            string positionFormat = "F" + Math.Clamp(station.PositionDecimals, 0, 6);

            ConnectionText = connection;
            _itemConnection.SetValue(_context.Transport?.Name ?? LanguageManager.Instance["SP_PlcNotBound"]);
            _itemState.SetValue(snapshot.HasData
                ? $"{snapshot.State} · {((ServoDriverState)snapshot.State).ToDisplayText()}"
                : "—");
            _itemStep.SetValue(snapshot.CurrentStep > 0 ? snapshot.CurrentStep.ToString() : "—");

            _itemPressure.Unit = unit;
            _itemPressure.SetValue(converter.FormatFromKg(snapshot.PressureKg));

            _itemPosition.Unit = "mm";
            _itemPosition.SetValue(snapshot.PositionMm.ToString(positionFormat));

            _itemSpeed.Unit = "mm/s";
            _itemSpeed.SetValue(snapshot.SpeedMmPerSec.ToString("F1"));

            _itemVoltage.Unit = "V";
            _itemVoltage.SetValue((snapshot.VoltageMv / 1000.0).ToString("F3"));

            _itemRasterPulse.SetValue(snapshot.IsReady ? "Ready" : "—");
            _itemServoEnable.SetValue(snapshot.EnableState != 0 || snapshot.SoftwareEnableState != 0
                ? LanguageManager.Instance["SP_Fig_ServoEnabled"]
                : LanguageManager.Instance["SP_Fig_ServoDisabled"]);

            _itemFault.SetValue(
                snapshot.NgCode == 0 ? "—" : ServoPressEnumText.ToFaultDisplayText(snapshot.NgCode),
                isAlert: snapshot.NgCode != 0);
            _itemHistoryFault.SetValue(snapshot.HistoryFaultCode == 0
                ? "—"
                : ServoPressEnumText.ToFaultDisplayText(snapshot.HistoryFaultCode));

            _itemIo.SetValue($"IN 0x{snapshot.InputPortBits:X4} / OUT 0x{snapshot.OutputPortBits:X4}");
        }

        /// <inheritdoc />
        public void RefreshTexts()
        {
            // 文本全部按资源键实时取词：清指纹强制下一轮重算，并让 12 格标签重取词
            _lastKey = default;
            foreach (ServoPressDebugItemViewModel item in RealtimeItems)
            {
                item.RefreshLabel();
            }

            RefreshRealtime();
        }

        /// <inheritdoc />
        public Task InitializeAsync()
        {
            RefreshRealtime();
            return Task.CompletedTask;
        }

        /// <summary>
        /// 实时数据指纹：只含界面可见字段的值相等比较载体（record 字段全等即无变化）。
        /// </summary>
        private readonly record struct ServoPressRealtimeKey(
            string Connection,
            bool HasData,
            int State,
            int CurrentStep,
            double PressureKg,
            double PositionMm,
            double SpeedMmPerSec,
            short VoltageMv,
            int EnableState,
            int NgCode,
            int HistoryFaultCode,
            int InputPortBits,
            int OutputPortBits,
            bool IsReady,
            string TriggerStatus);

        #endregion

        #region 手动操作

        /// <summary>伺服使能（1300 = 1）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ServoEnableCommand { get; }

        /// <summary>报警清除（1304 脉冲）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ResetAlarmCommand { get; }

        /// <summary>复位回原（1363 脉冲）</summary>
        public ReactiveCommand<RxVoid, RxVoid> HomeReturnCommand { get; }

        /// <summary>自动/手动切换（1364 取反）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ToggleAutoManualCommand { get; }

        /// <summary>正向点动按下</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogForwardStartCommand { get; }

        /// <summary>正向点动松开</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogForwardStopCommand { get; }

        /// <summary>反向点动按下</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogBackwardStartCommand { get; }

        /// <summary>反向点动松开</summary>
        public ReactiveCommand<RxVoid, RxVoid> JogBackwardStopCommand { get; }

        /// <summary>原点标定（8968 脉冲）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ZeroPointCommand { get; }

        /// <summary>零漂校正（8969 脉冲）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ZeroDriftCommand { get; }

        /// <summary>单步触发（写 F4-N 对应寄存器 9216 + N - 1；从主页迁入）</summary>
        public ReactiveCommand<RxVoid, RxVoid> TriggerStepCommand { get; }

        /// <summary>单步触发的步序号（1..64）</summary>
        public int TriggerStepNumber
        {
            get => _triggerStepNumber;
            set => this.RaiseAndSetIfChanged(
                ref _triggerStepNumber, Math.Clamp(value, 1, ServoPressStep.MaxSteps));
        }

        /// <summary>
        /// 点动速度（首帧取工位参数 JogSpeed，之后只在内存生效，不写 PLC——
        /// 避免每次微调输入框都发一次写寄存器；下次「点动启动」时作为入参写入 JogSpeedWrite）。
        /// </summary>
        public int JogSpeedValue
        {
            get => _jogSpeedValue;
            set => this.RaiseAndSetIfChanged(ref _jogSpeedValue, Math.Max(0, value));
        }

        private async Task ServoEnableAsync() => await ExecuteAsync(
            "软件使能",
            plc => ServoPressCommandExecutor.EnableSoftwareAsync(plc));

        private async Task ResetAlarmAsync() => await ExecuteAsync(
            "报警清除",
            plc => ServoPressCommandExecutor.ClearAlarmAsync(plc, _context.StationSection));

        private async Task HomeReturnAsync() => await ExecuteAsync(
            "复位回原",
            plc => ServoPressCommandExecutor.HomeReturnAsync(plc, _context.StationSection));

        private async Task ToggleAutoManualAsync() => await ExecuteAsync(
            "手/自动切换",
            plc => ServoPressCommandExecutor.PulseRegisterAsync(plc, ServoPressPlcAddresses.AutoManualSwitchSoftware, _context.StationSection.TriggerPulseMs));

        private async Task StartJogAsync(bool positive) => await ExecuteAsync(
            positive ? "正向点动" : "反向点动",
            async plc =>
            {
                // 先写点动速度 G0-41(32809, 0.1mm/s)，再发 F3 点动触发
                await plc.WriteHoldingRegistersAsync(32809, [unchecked((ushort)Math.Clamp(JogSpeedValue, 0, 65535))], ServoPressRequestPriority.High).ConfigureAwait(false);
                await ServoPressCommandExecutor.JogAsync(plc, positive, active: true).ConfigureAwait(false);
            });

        private async Task StopJogAsync(bool positive) => await ExecuteAsync(
            positive ? "正向点动停止" : "反向点动停止",
            plc => ServoPressCommandExecutor.JogAsync(plc, positive, active: false));

        /// <summary>统一执行一次 PLC 动作：未连接即日志提示，异常隔离并回显</summary>
        private async Task ExecuteAsync(string actionName, Func<IServoPressTransport, Task> action)
        {
            IServoPressTransport? plc = _context.Transport;
            if (plc is null || !plc.IsConnected)
            {
                AppendLog($"{actionName} → {LanguageManager.Instance["SP_PlcNotConnected"]}");
                return;
            }

            try
            {
                await action(plc).ConfigureAwait(false);
                AppendLog($"{actionName} → OK");
            }
            catch (Exception ex)
            {
                AppLogger.Error(
                    $"[{StationName}] 调试操作「{actionName}」失败：{ex.Message}", ex, "ServoPress", category: LogCategory.Test);
                AppendLog($"{actionName} → {ex.Message}");
            }
        }

        #endregion

        #region 寄存器读写调试

        /// <summary>调试地址（文本；改动后按类型读/写）</summary>
        public string DebugAddress
        {
            get => _debugAddress;
            set => this.RaiseAndSetIfChanged(ref _debugAddress, value ?? string.Empty);
        }

        /// <summary>数据类型选项索引（0 = Int16，1 = Int32）</summary>
        public int DebugValueTypeIndex
        {
            get => _debugValueTypeIndex;
            set => this.RaiseAndSetIfChanged(ref _debugValueTypeIndex, Math.Clamp(value, 0, 1));
        }

        /// <summary>数据类型选项（下拉显示）</summary>
        public IReadOnlyList<string> DebugValueTypes { get; } = ["Int16", "Int32"];

        /// <summary>本次写入值（Int16/Int32 共用文本，按类型解析）</summary>
        public string DebugWriteValue { get; set; } = "0";

        /// <summary>读回值显示</summary>
        public string DebugReadValue
        {
            get => _debugReadValue;
            private set => this.RaiseAndSetIfChanged(ref _debugReadValue, value);
        }

        /// <summary>读地址命令（PlcAccessGuard 校验读写权限）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ReadRegisterCommand { get; }

        /// <summary>写地址命令（PlcAccessGuard 校验读写权限）</summary>
        public ReactiveCommand<RxVoid, RxVoid> WriteRegisterCommand { get; }

        /// <summary>清空回显</summary>
        public ReactiveCommand<RxVoid, RxVoid> ClearLogCommand { get; }

        /// <summary>响应回显行（固定上限，超出移除最旧）</summary>
        public ObservableCollection<string> LogLines { get; } = [];

        private async Task ReadRegisterAsync()
        {
            if (_context.Transport is not { IsConnected: true } plc)
            {
                AppendLog($"读取 {DebugAddress} → {LanguageManager.Instance["SP_PlcNotConnected"]}");
                return;
            }

            string address = DebugAddress.Trim();
            if (address.Length == 0)
            {
                return;
            }

            try
            {
                string value = DebugValueTypeIndex == 1
                    ? (await plc.ReadAsync<int>(address).ConfigureAwait(false)).ToString()
                    : (await plc.ReadAsync<short>(address).ConfigureAwait(false)).ToString();
                DebugReadValue = value;
                AppendLog($"读取 {address} = {value}");
            }
            catch (Exception ex)
            {
                DebugReadValue = "—";
                AppLogger.Error(
                    $"[{StationName}] 调试读取 {address} 失败：{ex.Message}", ex, "ServoPress", category: LogCategory.Test);
                AppendLog($"读取 {address} → {ex.Message}");
            }
        }

        private async Task WriteRegisterAsync()
        {
            if (_context.Transport is not { IsConnected: true } plc)
            {
                AppendLog($"写入 {DebugAddress} → {LanguageManager.Instance["SP_PlcNotConnected"]}");
                return;
            }

            string address = DebugAddress.Trim();
            if (address.Length == 0)
            {
                return;
            }

            try
            {
                if (DebugValueTypeIndex == 1)
                {
                    int intValue = int.Parse(DebugWriteValue);
                    await plc.WriteAsync(address, intValue).ConfigureAwait(false);
                    AppendLog($"写入 {address} = {intValue} (Int32)");
                }
                else
                {
                    short shortValue = short.Parse(DebugWriteValue);
                    await plc.WriteAsync(address, shortValue).ConfigureAwait(false);
                    AppendLog($"写入 {address} = {shortValue} (Int16)");
                }
            }
            catch (FormatException)
            {
                AppendLog($"写入 {address} → 数值格式非法：{DebugWriteValue}");
            }
            catch (Exception ex)
            {
                AppLogger.Error(
                    $"[{StationName}] 调试写入 {address} 失败：{ex.Message}", ex, "ServoPress", category: LogCategory.Test);
                AppendLog($"写入 {address} → {ex.Message}");
            }
        }

        private void AppendLog(string line)
        {
            string stamped = $"{DateTime.Now:HH:mm:ss.fff}  {line}";
            ExecuteOnUIThread(() =>
            {
                LogLines.Add(stamped);
                while (LogLines.Count > MaxLogLines)
                {
                    LogLines.RemoveAt(0);
                }
            });
        }

        private void ClearLog() => ExecuteOnUIThread(LogLines.Clear);

        #endregion
    }
}
