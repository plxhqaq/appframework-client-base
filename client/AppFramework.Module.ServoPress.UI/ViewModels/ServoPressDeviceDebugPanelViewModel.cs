// ============================================================================
//  文件：ServoPressDeviceDebugPanelViewModel.cs
//  说明：伺服压机设备调试工位卡片 ViewModel（实现宿主契约 IDeviceDebugStationPanel）。
//        页面职责："显示各读取信息 + 各种手动按钮"，布局照扭力调试页做成卡片墙：
//        · 卡片 A 实时数据：10 格读数（状态/步序/压力/位置/故障码/使能/电压/光栅脉冲/
//          速度/历史故障），5 列 × 2 行、末列加宽容纳故障文本，200ms 刷新，record 指纹相等则整轮跳过；
//          光栅脉冲格默认显示换算 mm 值，点击切换为原始脉冲值；
//        · 卡片 B 手动操作：手自动切换/报警清除 → 复位回原/零漂校正 →
//          正负点动 → 光栅尺清零/伺服使能（主页已不再暴露这些能力）；
//        · 卡片 C IO 监控：SI1..SI12 与 SO1..SO8 状态灯（输入输出都监控）；
//          输入组末两盏 FN12/FN13 = U5-17 功能位（报警清除/物料检测，与老程序 IO 页同址）。
//        单步触发、寄存器读写与响应回显由设备功能页（通用 PLC 功能页）提供，此处不再重复。
// ============================================================================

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
using AppFramework.Service.Persistence;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>
    /// 单工位伺服压机调试卡片：PLC 实时状态 + 手动按钮组。
    /// </summary>
    public sealed class ServoPressDeviceDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel
    {
        private readonly ServoPressContext _context;

        /// <summary>
        /// 上一轮实时数据指纹（record 值相等，零字符串分配）。
        /// 刻意不包含 SampledAt：采样时刻每轮必变，算进去会让比较永远不相等。
        /// </summary>
        private ServoPressRealtimeKey _lastKey;

        private string _connectionText = string.Empty;
        private int _jogSpeedValue;
        private bool _rasterShowPulseRaw;

        #region 卡片 A 实时数据项（字段持有便于按名刷新，集合只作界面数据源）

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
                "光栅尺清零", plc => ServoPressCommandExecutor.OriginCalibrationAsync(plc, _context.StationSection)));
            ZeroDriftCommand = ReactiveCommand.CreateFromTask(() => ExecuteAsync(
                "零漂校正", plc => ServoPressCommandExecutor.ZeroDriftCorrectionAsync(plc, _context.StationSection)));

            RealtimeItems =
            [
                _itemState,
                _itemStep,
                _itemPressure,
                _itemPosition,
                _itemFault,
                _itemServoEnable,
                _itemVoltage,
                _itemRasterPulse,
                _itemSpeed,
                _itemHistoryFault,
            ];
            // 行主序编号 → 5 列 × 2 行单元格坐标（故障码/历史故障同处最右加宽列）
            for (int i = 0; i < RealtimeItems.Count; i++)
            {
                RealtimeItems[i].LayoutRow = i / 5;
                RealtimeItems[i].LayoutColumn = i % 5;
            }
            _itemRasterPulse.EnableTap(ToggleRasterPulseDisplay);

            // SI1..SI12 功能描述 = P5-20/80..90 出厂输入功能映射预设（物料检测 P5-91 默认未映射，不占 SI 位）
            string[] inputDescriptionKeys =
            [
                "SP_Dbg_SiEnable", "SP_Dbg_SiStart", "SP_Dbg_SiPause", "SP_Dbg_SiEStop",
                "SP_Dbg_SiResetHome", "SP_Dbg_SiAutoManual", "SP_Dbg_SiJogDown", "SP_Dbg_SiJogUp",
                "SP_Dbg_SiLightCurtain", "SP_Dbg_SiOrigin", "SP_Dbg_SiUpperLimit", "SP_Dbg_SiLowerLimit",
            ];
            List<ServoPressIoLampViewModel> inputLamps = [.. Enumerable.Range(1, 12).Select(i => new ServoPressIoLampViewModel($"SI{i}", inputDescriptionKeys[i - 1]))];
            // 报警清除/物料检测不在物理 SI 端子上，取 U5-17 输入功能状态 bit12/bit13（老程序 IO 页同址），归入输入灯组末尾
            inputLamps.Add(new("FN12", "SP_Dbg_FnAlarmClear"));
            inputLamps.Add(new("FN13", "SP_Dbg_FnMaterialInspection"));
            InputLamps = inputLamps;
            OutputLamps = [.. Enumerable.Range(1, 8).Select(i => new ServoPressIoLampViewModel($"SO{i}"))];

            _jogSpeedValue = context.StationSection.GetPressInt("G0-41");

            RefreshRealtime();
        }

        /// <inheritdoc />
        public string StationName => _context.StationName;

        /// <inheritdoc />
        public int StationNumber => _context.StationNumber;

        #region 实时状态（卡片 A：10 格读数 + 卡片 C：IO 状态灯）

        /// <summary>卡片 A 的 10 格读数（固定顺序；界面按 5 列 × 2 行网格摆放，格坐标见 LayoutRow/LayoutColumn）</summary>
        public IReadOnlyList<ServoPressDebugItemViewModel> RealtimeItems { get; }

        /// <summary>卡片 C 输入端子灯（SI1..SI12 取快照 U5-15 物理输入位；末两盏 FN12/FN13 取 U5-17 功能位 报警清除/物料检测）</summary>
        public IReadOnlyList<ServoPressIoLampViewModel> InputLamps { get; }

        /// <summary>卡片 C 输出端子灯（SO1..SO8，取快照 U5-16 物理输出位）</summary>
        public IReadOnlyList<ServoPressIoLampViewModel> OutputLamps { get; }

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
                snapshot.SoftwareEnableState,
                snapshot.RasterPulse,
                snapshot.NgCode,
                snapshot.HistoryFaultCode,
                snapshot.InputPortBits,
                snapshot.OutputPortBits,
                snapshot.FunctionInputBits,
                _context.TriggerStatusText);

            if (key == _lastKey)
            {
                return;
            }

            _lastKey = key;

            string positionFormat = "F" + Math.Clamp(station.PositionDecimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);

            ConnectionText = connection;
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

            // 光栅脉冲格：默认按 G0-71 分辨率换算成 mm，点击切换为原始脉冲值（ToolTip 提示可切换）
            if (_rasterShowPulseRaw)
            {
                _itemRasterPulse.Unit = LanguageManager.Instance["SP_Dbg_UnitPulseRaw"];
                _itemRasterPulse.SetValue(snapshot.HasData ? snapshot.RasterPulse.ToString() : "—");
            }
            else
            {
                _itemRasterPulse.Unit = "mm";
                _itemRasterPulse.SetValue(snapshot.HasData
                    ? (snapshot.RasterPulse / (double)RasterResolutionPulsesPerMm(station)).ToString(positionFormat)
                    : "—");
            }

            _itemRasterPulse.SetHint(LanguageManager.Instance["SP_Dbg_RasterPulseHint"]);
            _itemServoEnable.SetValue(snapshot.EnableState != 0 || snapshot.SoftwareEnableState != 0
                ? LanguageManager.Instance["SP_Fig_ServoEnabled"]
                : LanguageManager.Instance["SP_Fig_ServoDisabled"]);

            _itemFault.SetValue(
                snapshot.NgCode == 0 ? "—" : ServoPressEnumText.ToFaultDisplayText(snapshot.NgCode),
                isAlert: snapshot.NgCode != 0);
            _itemHistoryFault.SetValue(snapshot.HistoryFaultCode == 0
                ? "—"
                : ServoPressEnumText.ToFaultDisplayText(snapshot.HistoryFaultCode));

            // 卡片 C IO 状态灯：输入 SI1..SI12 / 输出 SO1..SO8（指纹含两组位，变化才到这）
            for (int i = 0; i < 12; i++)
            {
                InputLamps[i].SetOn((snapshot.InputPortBits & (1 << i)) != 0);
            }

            // 输入组末两盏 = U5-17 功能位：bit12 报警清除、bit13 物料检测
            InputLamps[12].SetOn(snapshot.IsAlarmClearInput);
            InputLamps[13].SetOn(snapshot.IsMaterialInspectionInput);

            for (int i = 0; i < OutputLamps.Count; i++)
            {
                OutputLamps[i].SetOn((snapshot.OutputPortBits & (1 << i)) != 0);
            }
        }

        /// <summary>切换光栅脉冲格显示模式（换算 mm ↔ 原始脉冲），清指纹让下一句立即重刷</summary>
        private void ToggleRasterPulseDisplay()
        {
            _rasterShowPulseRaw = !_rasterShowPulseRaw;
            _lastKey = default;
            RefreshRealtime();
        }

        /// <summary>G0-71 外部光栅尺分辨率（脉冲/mm）；参数未加载或非正数时按目录默认 1000 兜底</summary>
        private static int RasterResolutionPulsesPerMm(ServoPressStationSection station)
        {
            int resolution = station.ExternalRasterResolutionPulsesPerMm;
            return resolution > 0 ? resolution : 1000;
        }

        /// <inheritdoc />
        public void RefreshTexts()
        {
            // 文本全部按资源键实时取词：清指纹强制下一轮重算，并让 10 格标签与输入灯描述重取词
            _lastKey = default;
            foreach (ServoPressDebugItemViewModel item in RealtimeItems)
            {
                item.RefreshLabel();
            }
            foreach (ServoPressIoLampViewModel lamp in InputLamps)
            {
                lamp.RefreshText();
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
            int SoftwareEnableState,
            long RasterPulse,
            int NgCode,
            int HistoryFaultCode,
            int InputPortBits,
            int OutputPortBits,
            int FunctionInputBits,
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

        /// <summary>光栅尺清零（F3-08，8968 脉冲；把当前光栅尺读数置零，非电机原点）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ZeroPointCommand { get; }

        /// <summary>零漂校正（8969 脉冲）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ZeroDriftCommand { get; }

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

        /// <summary>统一执行一次 PLC 动作：未连接直接忽略，异常隔离记日志</summary>
        private async Task ExecuteAsync(string actionName, Func<IServoPressTransport, Task> action)
        {
            IServoPressTransport? plc = _context.Transport;
            if (plc is null || !plc.IsConnected)
            {
                AppLogger.Warn(
                    $"[{StationName}] 调试操作「{actionName}」未执行：{LanguageManager.Instance["SP_PlcNotConnected"]}",
                    "ServoPress", LogCategory.Test);
                return;
            }

            try
            {
                await action(plc).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error(
                    $"[{StationName}] 调试操作「{actionName}」失败：{ex.Message}", ex, "ServoPress", category: LogCategory.Test);
            }
        }

        #endregion
    }
}
