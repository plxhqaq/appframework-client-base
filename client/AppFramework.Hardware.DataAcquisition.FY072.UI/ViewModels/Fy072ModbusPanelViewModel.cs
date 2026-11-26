// ============================================================================
//  文件：Fy072ModbusPanelViewModel.cs
//  说明：FY072 Modbus-RTU 参数配置子面板 VM（完整对齐 ForceDisplacementBoxTool 的
//        ModbusRtuViewModel/ModbusRtuView 能力，底层沿用 Fy072ModbusRtuClient）。
//        独立于 UDP 采集通道：用户填串口名/从站地址后连接，提供——
//        · 实时数据：显示重量/毛重/皮重/小数点/状态位（稳态·零位·毛净·上下超载），
//          连续轮询 + 读取一次，清零/去皮/清皮/X10/毛净切换 5 个操作命令；
//        · 参数读写：与老程序一致的 18 项，含 Int16/Int32 数值、单位/采样速率下拉、
//          软件版本/序列号/毛重只读，读取/写回按寄存器宽度分派（32 位走 3412 字交换）；
//        · 标定：零点/量程标定与校准状态；串口助手：原始十六进制收发；通讯日志环形。
//        阻塞式串口 IO 走后台线程；窗口关闭时由主 VM Dispose 关闭并释放串口客户端。
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Ports;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.DataAcquisition.FY072.Models;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.DataAcquisition.FY072.UI.ViewModels;

/// <summary>参数编辑器类型：数值输入 / 下拉选择 / 只读显示。</summary>
public enum ModbusFieldKind
{
    /// <summary>数值输入框（Int16 或 Int32）</summary>
    Numeric,
    /// <summary>下拉选择（枚举映射为选项文本）</summary>
    Choice,
    /// <summary>只读显示（读回值文本化，不参与写入）</summary>
    ReadOnly,
}

/// <summary>
/// 单个 Modbus 参数行：按 <see cref="Kind"/> 决定编辑器，按 <see cref="IsInt32"/> 决定读写字节宽度。
/// 数值/下拉可编辑；只读项仅回填 <see cref="DisplayText"/>。
/// </summary>
public sealed class ModbusParameter : ViewModelBase
{
    private decimal _numericValue;
    private string? _selectedOption;
    private string _displayText = "--";

    public ModbusParameter(
        string labelKey,
        ushort address,
        ModbusFieldKind kind,
        bool isInt32 = false,
        double minimum = double.MinValue,
        double maximum = double.MaxValue,
        IReadOnlyList<string>? options = null)
    {
        LabelKey = labelKey;
        Address = address;
        Kind = kind;
        IsInt32 = isInt32;
        Minimum = minimum;
        Maximum = maximum;
        Options = options;
    }

    /// <summary>标签本地化资源键</summary>
    public string LabelKey { get; }

    /// <summary>标签显示文本（按当前语言解析 <see cref="LabelKey"/>）</summary>
    public string Label => LanguageManager.Instance[LabelKey];

    /// <summary>编辑器类型</summary>
    public ModbusFieldKind Kind { get; }

    /// <summary>寄存器宽度：true=Int32（占两寄存器，3412 字交换），false=Int16</summary>
    public bool IsInt32 { get; }

    /// <summary>协议寄存器地址</summary>
    public ushort Address { get; }

    /// <summary>数值编辑器下限（仅 Numeric 生效）</summary>
    public double Minimum { get; }

    /// <summary>数值编辑器上限（仅 Numeric 生效）</summary>
    public double Maximum { get; }

    /// <summary>下拉候选项文本（仅 Choice 生效，索引即协议枚举值）</summary>
    public IReadOnlyList<string>? Options { get; }

    // 供视图用布尔可见性选择编辑器（避免额外值转换器）
    public bool IsNumeric => Kind == ModbusFieldKind.Numeric;
    public bool IsChoice => Kind == ModbusFieldKind.Choice;
    public bool IsReadOnlyField => Kind == ModbusFieldKind.ReadOnly;

    /// <summary>数值（Int16/Int32，读回/写回；数值编辑器直接绑定）</summary>
    public decimal NumericValue
    {
        get => _numericValue;
        set => this.RaiseAndSetIfChanged(ref _numericValue, value);
    }

    /// <summary>当前选中下拉项文本（写回时按其在 <see cref="Options"/> 中的索引映射为枚举值）</summary>
    public string? SelectedOption
    {
        get => _selectedOption;
        set => this.RaiseAndSetIfChanged(ref _selectedOption, value);
    }

    /// <summary>只读项显示文本（读回后回填）</summary>
    public string DisplayText
    {
        get => _displayText;
        set => this.RaiseAndSetIfChanged(ref _displayText, value);
    }

    /// <summary>把读回的原始寄存器整数套用至本行（按类型/宽度分派）。</summary>
    public void ApplyRaw(long raw)
    {
        switch (Kind)
        {
            case ModbusFieldKind.Numeric:
                NumericValue = raw;
                break;
            case ModbusFieldKind.Choice:
                if (Options is { Count: > 0 })
                {
                    int index = (int)raw;
                    if (index < 0)
                    {
                        index = 0;
                    }
                    if (index >= Options.Count)
                    {
                        index = Options.Count - 1;
                    }
                    SelectedOption = Options[index];
                }
                break;
            default:
                DisplayText = raw.ToString(CultureInfo.CurrentCulture);
                break;
        }
    }

    /// <summary>取本行待写入的原始寄存器整数（只读项返回 null 表示不写）。</summary>
    public long? ResolveRawForWrite()
    {
        switch (Kind)
        {
            case ModbusFieldKind.Numeric:
                return (long)NumericValue;
            case ModbusFieldKind.Choice:
                if (Options is { Count: > 0 })
                {
                    int idx = -1;
                    string target = SelectedOption ?? string.Empty;
                    for (int i = 0; i < Options.Count; i++)
                    {
                        if (string.Equals(Options[i], target, StringComparison.Ordinal))
                        {
                            idx = i;
                            break;
                        }
                    }
                    return idx < 0 ? 0 : idx;
                }
                return 0;
            default:
                return null;
        }
    }
}

/// <summary>FY072 Modbus-RTU 参数配置子面板 ViewModel。</summary>
public sealed class Fy072ModbusPanelViewModel : ViewModelBase, IDisposable
{
    private Fy072ModbusRtuClient? _client;
    private string _portName = "COM1";
    private decimal _slaveId = 1;
    private int _baudRate = 115200;
    private bool _isConnected;
    private string _statusMessage = string.Empty;

    // 实时数据
    private string _displayWeightText = "--";
    private string _grossWeightText = "--";
    private string _tareWeightText = "--";
    private string _unitText = "kg";
    private bool _isPolling;
    private bool _isStable;
    private bool _isZero;
    private bool _isNetMode;
    private bool _isOverload;
    private bool _isUnderload;
    private string _stableText = "--";
    private string _zeroText = "--";
    private string _netModeText = "--";
    private string _overloadText = "--";
    private string _underloadText = "--";

    private bool _busy;
    private string _calibWeightText = string.Empty;
    private string _calibStatusText = string.Empty;
    private string _rawHex = "01 03 00 00 00 02 C4 0B";
    private string _rawResponseText = string.Empty;

    /// <summary>串口收发日志保留上限（环形）</summary>
    private const int MaxSerialLogLines = 300;

    public Fy072ModbusPanelViewModel()
    {
        // 参数集合顺序 = 老程序参数页 UniformGrid(Columns=2) 行优先顺序
        IReadOnlyList<string> unitOptions = ["kg", "g", "t"];
        IReadOnlyList<string> rateOptions = BuildSamplingRateOptions();
        Parameters =
        [
            new("DWF_Fy072_DecimalPoint", ModbusRegister.DecimalPoint, ModbusFieldKind.Numeric, minimum: 0, maximum: 4),
            new("DWF_Fy072_StableRange", ModbusRegister.StableRange, ModbusFieldKind.Numeric, minimum: 0, maximum: 99),
            new("DWF_Fy072_Unit", ModbusRegister.Unit, ModbusFieldKind.Choice, options: unitOptions),
            new("DWF_Fy072_FilterLevel", ModbusRegister.FilterLevel, ModbusFieldKind.Numeric, minimum: 0, maximum: 5),
            new("DWF_Fy072_DivisionValue1", ModbusRegister.DivisionValue1, ModbusFieldKind.Numeric, minimum: -32768, maximum: 32767),
            new("DWF_Fy072_SlaveAddress", ModbusRegister.SlaveAddress, ModbusFieldKind.Numeric, minimum: 1, maximum: 32),
            new("DWF_Fy072_DivisionValue2", ModbusRegister.DivisionValue2, ModbusFieldKind.Numeric, minimum: -32768, maximum: 32767),
            new("DWF_Fy072_SamplingRate", ModbusRegister.AdSamplingRate, ModbusFieldKind.Choice, options: rateOptions),
            new("DWF_Fy072_FullRange", ModbusRegister.FullRange, ModbusFieldKind.Numeric, isInt32: true, minimum: int.MinValue, maximum: int.MaxValue),
            new("DWF_Fy072_SoftwareVersion", ModbusRegister.SoftwareVersion, ModbusFieldKind.ReadOnly),
            new("DWF_Fy072_MidRange", ModbusRegister.MidRange, ModbusFieldKind.Numeric, isInt32: true, minimum: int.MinValue, maximum: int.MaxValue),
            new("DWF_Fy072_SerialNumber", ModbusRegister.DeviceSerialNumber, ModbusFieldKind.ReadOnly, isInt32: true),
            new("DWF_Fy072_PowerOnZeroRange", ModbusRegister.PowerOnZeroRange, ModbusFieldKind.Numeric, minimum: 0, maximum: 100),
            new("DWF_Fy072_LowCompare", ModbusRegister.LowCompareValue, ModbusFieldKind.Numeric, isInt32: true, minimum: int.MinValue, maximum: int.MaxValue),
            new("DWF_Fy072_ManualZeroRange", ModbusRegister.ManualZeroRange, ModbusFieldKind.Numeric, minimum: 0, maximum: 100),
            new("DWF_Fy072_HighCompare", ModbusRegister.HighCompareValue, ModbusFieldKind.Numeric, isInt32: true, minimum: int.MinValue, maximum: int.MaxValue),
            new("DWF_Fy072_ZeroTrackRange", ModbusRegister.ZeroTrackRange, ModbusFieldKind.Numeric, minimum: -32768, maximum: 32767),
            new("DWF_Fy072_GrossWeight", ModbusRegister.GrossWeight, ModbusFieldKind.ReadOnly, isInt32: true),
        ];

        ConnectCommand = ReactiveCommand.CreateFromTask(ConnectAsync);
        DisconnectCommand = ReactiveCommand.Create(Disconnect);
        ReadAllCommand = ReactiveCommand.CreateFromTask(ReadAllAsync);
        WriteAllCommand = ReactiveCommand.CreateFromTask(WriteAllAsync);
        ReadWeightCommand = ReactiveCommand.CreateFromTask(ReadWeightAsync);
        TogglePollingCommand = ReactiveCommand.Create(TogglePolling);
        ZeroCommand = ReactiveCommand.CreateFromTask(() => OperateAsync(OperationCommand.Zero, "DWF_Fy072_ZeroDone"));
        TareCommand = ReactiveCommand.CreateFromTask(() => OperateAsync(OperationCommand.Tare, "DWF_Fy072_TareDone"));
        ClearTareCommand = ReactiveCommand.CreateFromTask(() => OperateAsync(OperationCommand.ClearTare, "DWF_Fy072_OpDone"));
        X10Command = ReactiveCommand.CreateFromTask(() => OperateAsync(OperationCommand.X10, "DWF_Fy072_OpDone"));
        ToggleGrossNetCommand = ReactiveCommand.CreateFromTask(() => OperateAsync(OperationCommand.ToggleGrossNet, "DWF_Fy072_OpDone"));
        RefreshPortsCommand = ReactiveCommand.Create(RefreshPorts);
        CalibrateZeroCommand = ReactiveCommand.CreateFromTask(CalibrateZeroAsync);
        CalibrateSpanCommand = ReactiveCommand.CreateFromTask(CalibrateSpanAsync);
        ReadCalibStatusCommand = ReactiveCommand.CreateFromTask(ReadCalibStatusAsync);
        SendRawCommand = ReactiveCommand.CreateFromTask(SendRawAsync);
        ClearSerialLogCommand = ReactiveCommand.Create(() => SerialLog.Clear());

        // 构造即枚举一次可用串口（UI 线程），为下拉预填候选
        RefreshPorts();
    }

    /// <summary>生成 AD 采样速率下拉项（0~8 索引对应协议枚举值，文本本地化为“N 次/秒”）。</summary>
    private static IReadOnlyList<string> BuildSamplingRateOptions()
    {
        int[] rates = [6, 12, 25, 50, 100, 200, 400, 800, 1600];
        string format = LanguageManager.Instance["DWF_Fy072_SamplingRateFormat"];
        var list = new List<string>(rates.Length);
        foreach (int r in rates)
        {
            list.Add(string.Format(CultureInfo.CurrentCulture, format, r));
        }
        return list;
    }

    /// <summary>串口名称（如 COM3）</summary>
    public string PortName
    {
        get => _portName;
        set => this.RaiseAndSetIfChanged(ref _portName, value);
    }

    /// <summary>从站地址（1~247，Modbus 标准从站范围；连接栏数值输入绑定）</summary>
    public decimal SlaveId
    {
        get => _slaveId;
        set => this.RaiseAndSetIfChanged(ref _slaveId, value);
    }

    /// <summary>波特率（采集盒子固定 115200，仍照老工具暴露可选）</summary>
    public int BaudRate
    {
        get => _baudRate;
        set => this.RaiseAndSetIfChanged(ref _baudRate, value);
    }

    /// <summary>常用波特率候选（供下拉选择）</summary>
    public IReadOnlyList<int> BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    /// <summary>是否已连接（串口打开成功）</summary>
    public bool IsConnected
    {
        get => _isConnected;
        private set => this.RaiseAndSetIfChanged(ref _isConnected, value);
    }

    /// <summary>状态/提示消息（本地化键或异常文本）</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        private set => this.RaiseAndSetIfChanged(ref _statusMessage, value);
    }

    // —— 实时数据 ——

    /// <summary>显示重量文本（带小数点格式化）</summary>
    public string DisplayWeightText
    {
        get => _displayWeightText;
        private set => this.RaiseAndSetIfChanged(ref _displayWeightText, value);
    }

    /// <summary>毛重文本</summary>
    public string GrossWeightText
    {
        get => _grossWeightText;
        private set => this.RaiseAndSetIfChanged(ref _grossWeightText, value);
    }

    /// <summary>皮重文本</summary>
    public string TareWeightText
    {
        get => _tareWeightText;
        private set => this.RaiseAndSetIfChanged(ref _tareWeightText, value);
    }

    /// <summary>单位文本（大字重量后缀，默认 kg）</summary>
    public string UnitText
    {
        get => _unitText;
        private set => this.RaiseAndSetIfChanged(ref _unitText, value);
    }

    /// <summary>是否正在轮询实时重量</summary>
    public bool IsPolling
    {
        get => _isPolling;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isPolling, value);
            this.RaisePropertyChanged(nameof(PollingToggleText));
        }
    }

    /// <summary>轮询按钮文本（开始/停止轮询）</summary>
    public string PollingToggleText => Tr(_isPolling ? "DWF_Fy072_StopPolling" : "DWF_Fy072_StartPolling");

    public bool IsStable { get => _isStable; private set => this.RaiseAndSetIfChanged(ref _isStable, value); }
    public bool IsZero { get => _isZero; private set => this.RaiseAndSetIfChanged(ref _isZero, value); }
    public bool IsNetMode { get => _isNetMode; private set => this.RaiseAndSetIfChanged(ref _isNetMode, value); }
    public bool IsOverload { get => _isOverload; private set => this.RaiseAndSetIfChanged(ref _isOverload, value); }
    public bool IsUnderload { get => _isUnderload; private set => this.RaiseAndSetIfChanged(ref _isUnderload, value); }

    /// <summary>稳态徽章文本（稳态/动态）</summary>
    public string StableText { get => _stableText; private set => this.RaiseAndSetIfChanged(ref _stableText, value); }

    /// <summary>零位徽章文本（零位/非零）</summary>
    public string ZeroText { get => _zeroText; private set => this.RaiseAndSetIfChanged(ref _zeroText, value); }

    /// <summary>毛净徽章文本（净重/毛重）</summary>
    public string NetModeText { get => _netModeText; private set => this.RaiseAndSetIfChanged(ref _netModeText, value); }

    /// <summary>上超载徽章文本（上超载/正常）</summary>
    public string OverloadText { get => _overloadText; private set => this.RaiseAndSetIfChanged(ref _overloadText, value); }

    /// <summary>下超载徽章文本（下超载/正常）</summary>
    public string UnderloadText { get => _underloadText; private set => this.RaiseAndSetIfChanged(ref _underloadText, value); }

    /// <summary>参数行集合（数值/下拉/只读混合，照老程序 18 项）</summary>
    public ObservableCollection<ModbusParameter> Parameters { get; }

    /// <summary>可选串口名列表（系统当前枚举，供下拉选择）</summary>
    public ObservableCollection<string> Ports { get; } = [];

    /// <summary>校准砝码重量文本（量程标定用，整数）</summary>
    public string CalibWeightText
    {
        get => _calibWeightText;
        set => this.RaiseAndSetIfChanged(ref _calibWeightText, value);
    }

    /// <summary>校准状态文本（点「读校准状态」刷新：完成/失败/倒计时）</summary>
    public string CalibStatusText
    {
        get => _calibStatusText;
        private set => this.RaiseAndSetIfChanged(ref _calibStatusText, value);
    }

    /// <summary>串口收发日志行（环形，照老工具“通讯日志”）</summary>
    public ObservableCollection<string> SerialLog { get; } = [];

    /// <summary>原始发送十六进制（空格分隔，串口助手）</summary>
    public string RawHex
    {
        get => _rawHex;
        set => this.RaiseAndSetIfChanged(ref _rawHex, value);
    }

    /// <summary>原始响应文本（点“发送”后回填）</summary>
    public string RawResponseText
    {
        get => _rawResponseText;
        private set => this.RaiseAndSetIfChanged(ref _rawResponseText, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> SendRawCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ClearSerialLogCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ConnectCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> DisconnectCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReadAllCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> WriteAllCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReadWeightCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> TogglePollingCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ZeroCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> TareCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ClearTareCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> X10Command { get; }
    public ReactiveCommand<RxVoid, RxVoid> ToggleGrossNetCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> RefreshPortsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CalibrateZeroCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CalibrateSpanCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ReadCalibStatusCommand { get; }

    private Task ConnectAsync()
    {
        if (_busy)
        {
            return Task.CompletedTask;
        }

        _busy = true;
        // F12-②：SerialPort.Open（client.Connect 内部）是同步阻塞调用，放到后台线程避免冻结 UI 线程。
        return Task.Run(() =>
        {
            try
            {
                byte slaveId = ParseSlaveId();
                var options = new Fy072ModbusOptions { PortName = PortName?.Trim() ?? string.Empty, SlaveId = slaveId, BaudRate = BaudRate };
                var client = new Fy072ModbusRtuClient(options);
                client.Log += OnClientLog;
                client.WeightReceived += OnWeightReceived;
                bool ok = client.Connect();
                if (ok)
                {
                    _client = client;
                    ExecuteOnUIThread(() =>
                    {
                        IsConnected = true;
                        StatusMessage = Tr("DWF_Fy072_Connected");
                    });
                }
                else
                {
                    client.Log -= OnClientLog;
                    client.WeightReceived -= OnWeightReceived;
                    client.Dispose();
                    ExecuteOnUIThread(() =>
                    {
                        IsConnected = false;
                        StatusMessage = Tr("DWF_Fy072_ConnectFail");
                    });
                }
            }
            catch (Exception ex)
            {
                ExecuteOnUIThread(() =>
                {
                    IsConnected = false;
                    StatusMessage = ex.Message;
                });
            }
            finally
            {
                _busy = false;
            }
        });
    }

    private void Disconnect()
    {
        StopPollingInternal();
        if (_client is not null)
        {
            _client.Log -= OnClientLog;
            _client.WeightReceived -= OnWeightReceived;
            _client.Dispose();
        }
        _client = null;
        IsConnected = false;
        StatusMessage = Tr("DWF_Fy072_Disconnected");
    }

    private Task ReadAllAsync() => WithClientAsync(client =>
    {
        byte slaveId = ParseSlaveId();
        // 阶段 1（性能优化 A2）：先在后台把 N 个寄存器一次性读完并攒结果，
        // 最后一次性 ExecuteOnUIThread 批量 ApplyRaw—— Dispatcher 往返从 N 降为 1。
        // Parameters 仅在构造时初始化、运行时不改动，从后台线程枚举安全（既有实现已同此前提）。
        var results = new List<(ModbusParameter Parameter, long Raw)>(Parameters.Count);
        foreach (ModbusParameter p in Parameters)
        {
            long raw = p.IsInt32 ? client.ReadInt32(p.Address, slaveId: slaveId) : client.ReadInt16(p.Address, slaveId: slaveId);
            results.Add((p, raw));
        }

        ExecuteOnUIThread(() =>
        {
            foreach ((ModbusParameter p, long raw) in results)
            {
                p.ApplyRaw(raw);
            }
        });
    }, "DWF_Fy072_ReadDone");

    private Task WriteAllAsync() => WithClientAsync(client =>
    {
        byte slaveId = ParseSlaveId();
        bool slaveAddrChanged = false;
        foreach (ModbusParameter p in Parameters)
        {
            long? raw = p.ResolveRawForWrite();
            if (raw is null)
            {
                continue; // 只读项不写
            }

            if (p.Address == ModbusRegister.SlaveAddress && (byte)raw.Value != slaveId)
            {
                slaveAddrChanged = true;
            }

            if (p.IsInt32)
            {
                client.WriteInt32(p.Address, ClampToInt32(raw.Value), slaveId: slaveId);
            }
            else
            {
                client.WriteInt16(p.Address, ClampToInt16(raw.Value), slaveId: slaveId);
            }
        }

        if (slaveAddrChanged)
        {
            // 从机地址已改：下一次通讯须用新地址（照老程序提示），覆盖通用“写入完成”
            ExecuteOnUIThread(() => StatusMessage = Tr("DWF_Fy072_WriteDone") + " · " + Tr("DWF_Fy072_SlaveAddrChangedHint"));
        }
    }, string.Empty);

    /// <summary>读取一次实时重量（显示重量/毛重/皮重/小数点/状态位）。</summary>
    private Task ReadWeightAsync() => WithClientAsync(client =>
    {
        WeightData d = client.ReadWeightData(slaveId: ParseSlaveId());
        ExecuteOnUIThread(() => ApplyWeightData(d));
    }, "DWF_Fy072_ReadDone");

    /// <summary>轮询开关（连续读实时重量，200ms 间隔）。</summary>
    private void TogglePolling()
    {
        Fy072ModbusRtuClient? client = _client;
        if (client is null || !client.IsConnected)
        {
            StatusMessage = Tr("DWF_Fy072_NotConnected");
            return;
        }

        if (IsPolling)
        {
            StopPollingInternal();
        }
        else
        {
            client.StartPolling(200);
            IsPolling = true;
        }
    }

    private void StopPollingInternal()
    {
        _client?.StopPolling();
        IsPolling = false;
    }

    private Task OperateAsync(OperationCommand command, string successKey) => WithClientAsync(
        client => client.ExecuteOperation(command, slaveId: ParseSlaveId()), successKey);

    /// <summary>枚举系统当前串口填充下拉（含占用/虚拟口；连接失败沿用既有 ConnectFail 提示）。</summary>
    private void RefreshPorts()
    {
        ExecuteOnUIThread(() =>
        {
            string[] names = SerialPort.GetPortNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            Ports.Clear();
            foreach (string name in names)
            {
                Ports.Add(name);
            }
            // 未选或选中项已不存在：默认选首个（无串口时保持原值可手动输入）
            if (Ports.Count > 0 && (string.IsNullOrWhiteSpace(PortName) || !Ports.Contains(PortName)))
            {
                PortName = Ports[0];
            }
        });
    }

    /// <summary>零点标定（选零点→执行校准）。</summary>
    private Task CalibrateZeroAsync() => WithClientAsync(
        client => client.CalibrateZero(slaveId: ParseSlaveId()), "DWF_Fy072_CalibDone");

    /// <summary>量程标定（选 1 点→写砝码重量→执行校准）；砝码重量非法时提示不下发。</summary>
    private Task CalibrateSpanAsync()
    {
        if (!TryParseInt(CalibWeightText, out int weight))
        {
            StatusMessage = Tr("DWF_Fy072_CalibWeightInvalid");
            return Task.CompletedTask;
        }

        return WithClientAsync(client => client.CalibrateSpan(weight, slaveId: ParseSlaveId()), "DWF_Fy072_CalibDone");
    }

    /// <summary>读校准状态（回 0015H：0=完成、-1=失败、其它=倒计时秒）并刷新状态文本。</summary>
    private Task ReadCalibStatusAsync() => WithClientAsync(client =>
    {
        short status = client.ReadCalibStatus(slaveId: ParseSlaveId());
        ExecuteOnUIThread(() => CalibStatusText = status switch
        {
            0 => Tr("DWF_Fy072_CalibComplete"),
            -1 => Tr("DWF_Fy072_CalibFailed"),
            _ => string.Format(CultureInfo.CurrentCulture, Tr("DWF_Fy072_CalibCountdown"), status),
        });
    }, "DWF_Fy072_ReadDone");

    /// <summary>把一次实时重量数据套用至显示字段与状态徽章（照老程序 ApplyWeightData）。</summary>
    private void ApplyWeightData(WeightData d)
    {
        string fmt = d.DecimalPoint > 0 ? "F" + d.DecimalPoint : "F0";
        double Scale(int v) => d.DecimalPoint > 0 ? v / Math.Pow(10, d.DecimalPoint) : v;
        DisplayWeightText = d.DisplayValue.ToString(fmt, CultureInfo.CurrentCulture);
        GrossWeightText = Scale(d.GrossWeight).ToString(fmt, CultureInfo.CurrentCulture);
        TareWeightText = Scale(d.TareWeight).ToString(fmt, CultureInfo.CurrentCulture);

        IsStable = d.Status.IsStable;
        IsZero = d.Status.IsZero;
        IsNetMode = d.Status.IsNetMode;
        IsOverload = d.Status.IsOverload;
        IsUnderload = d.Status.IsUnderload;

        StableText = Tr(IsStable ? "DWF_Fy072_StStable" : "DWF_Fy072_StDynamic");
        ZeroText = Tr(IsZero ? "DWF_Fy072_StZero" : "DWF_Fy072_StNonZero");
        NetModeText = Tr(IsNetMode ? "DWF_Fy072_StNet" : "DWF_Fy072_StGross");
        OverloadText = Tr(IsOverload ? "DWF_Fy072_StOverload" : "DWF_Fy072_StNormal");
        UnderloadText = Tr(IsUnderload ? "DWF_Fy072_StUnderload" : "DWF_Fy072_StNormal");
    }

    /// <summary>轮询/读重量事件回调（后台线程）：封送 UI 线程套用。</summary>
    private void OnWeightReceived(object? sender, WeightData data)
        => ExecuteOnUIThread(() => ApplyWeightData(data));

    /// <summary>在后台线程执行一次串口操作（未连接则提示），异常吞并记状态，成功置成功键。</summary>
    private Task WithClientAsync(Action<Fy072ModbusRtuClient> action, string successKey)
    {
        Fy072ModbusRtuClient? client = _client;
        if (client is null || !client.IsConnected)
        {
            ExecuteOnUIThread(() => StatusMessage = Tr("DWF_Fy072_NotConnected"));
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            try
            {
                action(client);
                ExecuteOnUIThread(() =>
                {
                    // 从机地址变更后由 action 自行提示时不覆盖；此处仅在未变更时置成功键
                    if (successKey != string.Empty)
                    {
                        StatusMessage = Tr(successKey);
                    }
                });
            }
            catch (Exception ex)
            {
                ExecuteOnUIThread(() => StatusMessage = ex.Message);
            }
        });
    }

    private static string Tr(string key) => LanguageManager.Instance[key];

    /// <summary>串口收发日志事件（后台线程）：封送 UI 线程追加环形日志</summary>
    private void OnClientLog(object? sender, string message)
    {
        ExecuteOnUIThread(() =>
        {
            SerialLog.Add(message);
            int excess = SerialLog.Count - MaxSerialLogLines;
            for (int i = 0; i < excess; i++)
            {
                SerialLog.RemoveAt(0);
            }
        });
    }

    /// <summary>原始十六进制下发（串口助手）：回显响应到 RawResponseText，失败记状态。</summary>
    private Task SendRawAsync() => WithClientAsync(
        client =>
        {
            string response = client.SendRawHex(RawHex?.Trim() ?? string.Empty);
            ExecuteOnUIThread(() => RawResponseText = response);
        },
        "DWF_Fy072_ReadDone");

    private static bool TryParseInt(string? text, out int value)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value)
           || int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>将写入值限幅到 Int16 范围（16 位寄存器，防越界）。</summary>
    private static short ClampToInt16(long value)
    {
        if (value > short.MaxValue)
        {
            return short.MaxValue;
        }
        if (value < short.MinValue)
        {
            return short.MinValue;
        }
        return (short)value;
    }

    /// <summary>将写入值限幅到 Int32 范围（32 位寄存器，防越界）。</summary>
    private static int ClampToInt32(long value)
    {
        if (value > int.MaxValue)
        {
            return int.MaxValue;
        }
        if (value < int.MinValue)
        {
            return int.MinValue;
        }
        return (int)value;
    }

    private byte ParseSlaveId()
    {
        // 数值输入已限幅 1~247，这里再夹一层防越界绑定/程序赋值，默认回退 1
        decimal v = _slaveId;
        if (v < 1)
        {
            v = 1;
        }
        else if (v > 247)
        {
            v = 247;
        }

        return (byte)Math.Round(v, MidpointRounding.AwayFromZero);
    }

    /// <summary>释放：停止轮询、关闭并释放串口客户端。</summary>
    public void Dispose()
    {
        StopPollingInternal();
        if (_client is not null)
        {
            _client.Log -= OnClientLog;
            _client.WeightReceived -= OnWeightReceived;
            _client.Dispose();
            _client = null;
        }
    }
}
