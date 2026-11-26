// ============================================================================
//  文件：PlcDeviceWindowViewModel.cs
//  说明：PLC 通用功能页内容 VM。聚合所有引用本 PLC 实例（PlcClient.Name == 设备名）的工位：
//        对每个工位按 ModuleId 解析模块描述符的 AddressTableFactory(stationNumber) 取声明地址表，
//        按工位/模块分块显示。仅窗口打开时以 1s 定时按地址类型逐行读取刷新（ReadAsync<T>，重入保护），
//        含写权限的地址按 AddressKind 生成自适应编辑器并可写回（IPlcClient.WriteAsync/WriteBitAsync）：
//        bool→开关、int/uint→带类型范围的整数框、float/double→最多 10 位小数框、string→文本框；
//        写入按钮用 SaveButtonControl 依结果反馈（成功对勾/失败叉号），失败经 AppMessage 按软件设置弹出。
//        只读 bool 用状态灯指示，其余类型显示当前值文本。
//        依赖仅 AppFramework.Module（模块注册表/工位运行时枚举）+ AppFramework.Hardware.PLC + AppFramework.UI（提示/按钮控件），不引宿主。
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.PLC.UI.ViewModels;

/// <summary>PLC 写入编辑器类型（按 <see cref="AddressKind"/> 生成）。</summary>
public enum PlcEditorKind
{
    /// <summary>无（只读地址，仅显示）</summary>
    None,
    /// <summary>开关（Bool）</summary>
    Toggle,
    /// <summary>整数框（Int16/Int32/UInt16/UInt32）</summary>
    Integer,
    /// <summary>数值框（Float/Double）</summary>
    Double,
    /// <summary>文本框（String）</summary>
    Text,
}

/// <summary>
/// PLC 功能页内容 ViewModel（每设备一实例，随窗口打开创建、关闭释放）。
/// </summary>
public sealed class PlcDeviceWindowViewModel : ViewModelBase, IDisposable
{
    /// <summary>读取刷新间隔（仅窗口打开期间运行）</summary>
    private const int PollIntervalMs = 1000;

    private readonly IPlcClient? _plc;
    private readonly IHardwareDevice _device;
    private readonly List<PlcAddressRowViewModel> _polledRows = [];
    private readonly DispatcherTimer? _timer;
    private bool _refreshing;
    private bool _disposed;

    /// <param name="device">目标 PLC 设备</param>
    /// <param name="plcManager">PLC 管理器（取裸客户端读写）</param>
    /// <param name="runtimeProvider">工位运行时枚举（找引用本 PLC 的工位）</param>
    /// <param name="moduleRegistry">测试模块注册表（按 ModuleId 取地址表工厂）</param>
    public PlcDeviceWindowViewModel(
        IHardwareDevice device,
        IPlcManager plcManager,
        IStationRuntimeProvider runtimeProvider,
        ITestModuleRegistry moduleRegistry)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _plc = plcManager?.GetOrDefault(device.Name);

        BuildBlocks(runtimeProvider, moduleRegistry);

        if (_plc is not null && _polledRows.Count > 0)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PollIntervalMs) };
            _timer.Tick += async (_, _) => await RefreshAsync();
            _timer.Start();
            _ = RefreshAsync();
        }
    }

    /// <summary>设备实例名（页头显示）</summary>
    public string DeviceName => _device.Name;

    /// <summary>是否有可轮询地址（无工位/无声明地址时页内提示）</summary>
    public bool HasAnyRow => _polledRows.Count > 0;

    /// <summary>分块视图（每工位/模块一块）</summary>
    public ObservableCollection<PlcModuleBlockViewModel> Blocks { get; } = [];

    private void BuildBlocks(IStationRuntimeProvider provider, ITestModuleRegistry registry)
    {
        if (provider is null || registry is null)
        {
            return;
        }

        foreach (IStationRuntime runtime in provider.Runtimes)
        {
            if (!string.Equals(runtime.PlcClient?.Name, _device.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ITestModuleDescriptor descriptor = registry.ResolveOrDefault(runtime.ModuleId);
            var block = new PlcModuleBlockViewModel(
                string.Format(CultureInfo.CurrentCulture, "{0}#{1} · {2}",
                    runtime.StationName, runtime.StationNumber, LanguageManager.Instance[descriptor.DisplayNameKey]),
                _plc);

            Func<int, IPlcAddressTable>? factory = descriptor.AddressTableFactory;
            if (factory is null)
            {
                block.NoDeclaredAddresses = true;
            }
            else
            {
                IPlcAddressTable table = factory(runtime.StationNumber);
                foreach (HardwareAddressPoint point in table.Points)
                {
                    PlcAddressRowViewModel row = new(point, _plc);
                    block.Rows.Add(row);
                    // 轮询范围含可写行：读回当前寄存器值以刷新「当前值」列并首次预填编辑器，消除「大片为空」
                    if (row.ShouldPoll)
                    {
                        _polledRows.Add(row);
                    }
                }
            }

            Blocks.Add(block);
        }
    }

    private async Task RefreshAsync()
    {
        if (_plc is null || _refreshing || _disposed)
        {
            return;
        }

        if (!_plc.IsConnected)
        {
            return;
        }

        _refreshing = true;
        try
        {
            // 按地址类型逐行读取：Bool/Int16/Int32/UInt16/UInt32/Float/Double/String 各按真实类型读，
            // 修复旧实现把所有地址都按 UInt16 读导致 Float/Int32/Bool 值错乱、看似「只读一次」。
            var snapshots = new List<(PlcAddressRowViewModel Row, object? Value)>(_polledRows.Count);
            foreach (PlcAddressRowViewModel row in _polledRows)
            {
                if (_disposed)
                {
                    break;
                }

                object? value = await ReadTypedAsync(_plc, row.Address, row.Kind).ConfigureAwait(false);
                snapshots.Add((row, value));
            }

            // 回到 UI 线程刷新绑定行（ExecuteOnUIThread 内部处理跨线程调度）
            ExecuteOnUIThread(() =>
            {
                foreach ((PlcAddressRowViewModel row, object? value) in snapshots)
                {
                    row.ApplyTypedValue(value);
                }
            });
        }
        catch
        {
            // 读取失败吞并（下个周期重试），不打断观察
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>
    /// 按 <see cref="AddressKind"/> 读单个地址的真实类型值；Channel/Custom 按原始字（UInt16）读作文本展示。
    /// 单行读失败返回 null（跳过，不中断整轮刷新）。
    /// </summary>
    private static async Task<object?> ReadTypedAsync(IPlcClient plc, string address, AddressKind kind)
    {
        try
        {
            return kind switch
            {
                AddressKind.Bool => await plc.ReadAsync<bool>(address).ConfigureAwait(false),
                AddressKind.Int16 => await plc.ReadAsync<short>(address).ConfigureAwait(false),
                AddressKind.UInt16 => await plc.ReadAsync<ushort>(address).ConfigureAwait(false),
                AddressKind.Int32 => await plc.ReadAsync<int>(address).ConfigureAwait(false),
                AddressKind.UInt32 => await plc.ReadAsync<uint>(address).ConfigureAwait(false),
                AddressKind.Float => await plc.ReadAsync<float>(address).ConfigureAwait(false),
                AddressKind.Double => await plc.ReadAsync<double>(address).ConfigureAwait(false),
                AddressKind.String => await plc.ReadAsync<string>(address).ConfigureAwait(false),
                AddressKind.Channel => await plc.ReadAsync<ushort>(address).ConfigureAwait(false),
                AddressKind.Custom => await plc.ReadAsync<ushort>(address).ConfigureAwait(false),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>释放：停止读取定时器（外壳窗口关闭时调用）。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Stop();
    }
}

/// <summary>单个工位/模块的 PLC 地址分块。</summary>
public sealed class PlcModuleBlockViewModel : ViewModelBase
{
    public PlcModuleBlockViewModel(string header, IPlcClient? plc)
    {
        Header = header;
        Plc = plc;
    }

    /// <summary>块标题（工位名 + 站号 + 模块名）</summary>
    public string Header { get; }

    /// <summary>本块 PLC 客户端（行写回用）</summary>
    public IPlcClient? Plc { get; }

    /// <summary>模块未声明地址表（true 时块内显示「无声明地址」）</summary>
    public bool NoDeclaredAddresses { get; set; }

    /// <summary>地址行</summary>
    public ObservableCollection<PlcAddressRowViewModel> Rows { get; } = [];
}

/// <summary>单个 PLC 地址行（键/地址/类型/权限/实时当前值 + 可写时自适应编辑器与写状态反馈）。</summary>
public sealed class PlcAddressRowViewModel : ViewModelBase
{
    private readonly HardwareAddressPoint _point;
    private readonly IPlcClient? _plc;
    private string _currentValueText = "--";
    private bool _boolValue;
    private decimal _numericValue;
    private string _editInput = string.Empty;
    private bool _editToggle;
    private SaveButtonState _writeState;
    private bool _seeded;
    private bool _writing;

    public PlcAddressRowViewModel(HardwareAddressPoint point, IPlcClient? plc)
    {
        _point = point;
        _plc = plc;

        Key = point.LogicalKey;
        Address = point.Address.PhysicalAddress;
        Kind = point.Address.Kind;
        EditorKind = ResolveEditor(point);
        TypeText = Kind.ToString();
        AccessText = LanguageManager.Instance[ResolveAccessKey(point.Address.Access)];
        // 地址描述为资源键，经 LanguageManager 解析为本地化文本；无键则不占行内第二行（G2-7b）
        DescriptionText = point.Address.DescriptionKey is { Length: > 0 } descKey
            ? LanguageManager.Instance[descKey]
            : string.Empty;
        IsWritable = EditorKind != PlcEditorKind.None && (point.Address.Access & AddressAccess.Write) == AddressAccess.Write;
        IsReadable = (point.Address.Access & AddressAccess.Read) == AddressAccess.Read;

        // 数值编辑器范围/精度按类型推断（int/uint 不带小数、float/double 最多 10 位小数）
        (Minimum, Maximum, DecimalPlaces) = ResolveNumericRange(Kind);

        WriteCommand = ReactiveCommand.CreateFromTask(WriteAsync);
    }

    /// <summary>逻辑键</summary>
    public string Key { get; }

    /// <summary>物理地址</summary>
    public string Address { get; }

    /// <summary>地址类型</summary>
    public AddressKind Kind { get; }

    /// <summary>类型文本</summary>
    public string TypeText { get; }

    /// <summary>权限文本（已本地化）</summary>
    public string AccessText { get; }

    /// <summary>描述文本（可空）</summary>
    public string DescriptionText { get; }

    /// <summary>是否有描述（空则不占行内第二行）</summary>
    public bool HasDescription => !string.IsNullOrEmpty(DescriptionText);

    /// <summary>编辑器类型</summary>
    public PlcEditorKind EditorKind { get; }

    /// <summary>可写（含 Write 权限且有可用编辑器）</summary>
    public bool IsWritable { get; }

    /// <summary>可读（含 Read 权限，纳入轮询）</summary>
    public bool IsReadable { get; }

    /// <summary>是否纳入轮询（可读行取当前值；可写行读回当前值刷新显示并首次预填编辑器）</summary>
    public bool ShouldPoll => IsReadable || IsWritable;

    /// <summary>只读行（无写权限，「写入」列留空）</summary>
    public bool IsReadOnlyRow => !IsWritable;

    /// <summary>「当前值」列 bool 用状态灯显示（可读且类型为 Bool）</summary>
    public bool ShowBoolLamp => Kind == AddressKind.Bool;

    /// <summary>「当前值」列文本显示（非 bool）</summary>
    public bool ShowValueText => Kind != AddressKind.Bool;

    /// <summary>开关编辑器（可写 bool）</summary>
    public bool IsToggleEditor => IsWritable && EditorKind == PlcEditorKind.Toggle;

    /// <summary>整数编辑器（可写 int/uint）</summary>
    public bool IsIntegerEditor => IsWritable && EditorKind == PlcEditorKind.Integer;

    /// <summary>浮点编辑器（可写 float/double）</summary>
    public bool IsFloatEditor => IsWritable && EditorKind == PlcEditorKind.Double;

    /// <summary>文本编辑器（可写 string）</summary>
    public bool IsTextEditor => IsWritable && EditorKind == PlcEditorKind.Text;

    /// <summary>数值编辑器最小值（按类型）</summary>
    public decimal Minimum { get; }

    /// <summary>数值编辑器最大值（按类型）</summary>
    public decimal Maximum { get; }

    /// <summary>数值编辑器小数位（int/uint=0，float/double=10）</summary>
    public int DecimalPlaces { get; }

    /// <summary>实时当前值文本（1s 刷新）</summary>
    public string CurrentValueText
    {
        get => _currentValueText;
        private set => this.RaiseAndSetIfChanged(ref _currentValueText, value);
    }

    /// <summary>当前 bool 值（驱动状态灯；可写 bool 首次预填开关）</summary>
    public bool BoolValue
    {
        get => _boolValue;
        private set => this.RaiseAndSetIfChanged(ref _boolValue, value);
    }

    /// <summary>数值编辑输入（int/uint/float/double 写回来源）</summary>
    public decimal NumericValue
    {
        get => _numericValue;
        set => this.RaiseAndSetIfChanged(ref _numericValue, value);
    }

    /// <summary>文本编辑输入（String 型写回来源）</summary>
    public string EditInput
    {
        get => _editInput;
        set => this.RaiseAndSetIfChanged(ref _editInput, value);
    }

    /// <summary>开关编辑输入（Bool 型写回来源）</summary>
    public bool EditToggle
    {
        get => _editToggle;
        set => this.RaiseAndSetIfChanged(ref _editToggle, value);
    }

    /// <summary>写入按钮状态（双向绑到 SaveButtonControl：Saving 转圈 / Success 对勾 / Failed 叉号）</summary>
    public SaveButtonState WriteState
    {
        get => _writeState;
        set => this.RaiseAndSetIfChanged(ref _writeState, value);
    }

    /// <summary>写回命令</summary>
    public ReactiveCommand<RxVoid, RxVoid> WriteCommand { get; }

    /// <summary>
    /// 应用一轮按类型读回值：刷新「当前值」文本/状态灯；对可写行在首次读到有效值时用其预填编辑器
    /// （仅一次，之后不覆盖用户输入）。读失败（null）显示占位符。
    /// </summary>
    public void ApplyTypedValue(object? value)
    {
        if (value is null)
        {
            CurrentValueText = "--";
            return;
        }

        CurrentValueText = FormatValue(value);

        if (Kind == AddressKind.Bool)
        {
            BoolValue = ToBool(value);
        }

        if (IsWritable && !_seeded)
        {
            SeedEditor(value);
            _seeded = true;
        }
    }

    private void SeedEditor(object value)
    {
        switch (Kind)
        {
            case AddressKind.Bool:
                EditToggle = ToBool(value);
                break;
            case AddressKind.String:
                EditInput = value.ToString() ?? string.Empty;
                break;
            default:
                try
                {
                    NumericValue = Convert.ToDecimal(value, CultureInfo.CurrentCulture);
                }
                catch
                {
                    // 无法转数值则保留默认 0，不覆盖
                }

                break;
        }
    }

    private static bool ToBool(object value)
        => value switch
        {
            bool b => b,
            _ => Convert.ToInt64(value, CultureInfo.CurrentCulture) != 0,
        };

    private string FormatValue(object value) => value switch
    {
        bool b => b ? "1" : "0",
        float f => f.ToString(CultureInfo.CurrentCulture),
        double d => d.ToString(CultureInfo.CurrentCulture),
        IFormattable fm => fm.ToString(null, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private async Task<RxVoid> WriteAsync()
    {
        if (_plc is null || !IsWritable || _writing)
        {
            return RxVoid.Default;
        }

        _writing = true;
        WriteState = SaveButtonState.Saving;
        // 不 ConfigureAwait(false)：ReactiveCommand 在 UI 线程执行，await 后回到 UI 线程置状态，
        // 保证 WriteState 的 PropertyChanged 在 UI 线程触发（供 SaveButtonControl 绑定）。
        try
        {
            await WriteCoreAsync(_plc);
            WriteState = SaveButtonState.Success;
        }
        catch (Exception ex)
        {
            WriteState = SaveButtonState.Failed;
            // 失败按软件设置经 AppMessage 弹出（Growl/居中自动切换）；异常消息已是本地化 EXC_PlcWriteFail
            AppMessage.Error(ex.Message);
        }
        finally
        {
            _writing = false;
        }

        return RxVoid.Default;
    }

    private Task WriteCoreAsync(IPlcClient plc)
    {
        return Kind switch
        {
            AddressKind.Bool => plc.WriteBitAsync(Address, EditToggle),
            AddressKind.Int16 => plc.WriteAsync(Address, (short)ClampToLong(NumericValue, short.MinValue, short.MaxValue)),
            AddressKind.UInt16 => plc.WriteAsync(Address, (ushort)ClampToLong(NumericValue, 0, ushort.MaxValue)),
            AddressKind.Int32 => plc.WriteAsync(Address, (int)ClampToLong(NumericValue, int.MinValue, int.MaxValue)),
            AddressKind.UInt32 => plc.WriteAsync(Address, (uint)ClampToLong(NumericValue, 0, uint.MaxValue)),
            AddressKind.Float => plc.WriteAsync(Address, (float)NumericValue),
            AddressKind.Double => plc.WriteAsync(Address, (double)NumericValue),
            AddressKind.String => plc.WriteAsync(Address, EditInput?.Trim() ?? string.Empty),
            _ => Task.CompletedTask,
        };
    }

    private static long ClampToLong(decimal value, long min, long max)
    {
        decimal rounded = Math.Round(value, 0, MidpointRounding.AwayFromZero);
        if (rounded < min)
        {
            return min;
        }

        if (rounded > max)
        {
            return max;
        }

        return (long)rounded;
    }

    private static PlcEditorKind ResolveEditor(HardwareAddressPoint point) => point.Address.Kind switch
    {
        AddressKind.Bool => PlcEditorKind.Toggle,
        AddressKind.Int16 => PlcEditorKind.Integer,
        AddressKind.Int32 => PlcEditorKind.Integer,
        AddressKind.UInt16 => PlcEditorKind.Integer,
        AddressKind.UInt32 => PlcEditorKind.Integer,
        AddressKind.Float => PlcEditorKind.Double,
        AddressKind.Double => PlcEditorKind.Double,
        AddressKind.String => PlcEditorKind.Text,
        _ => PlcEditorKind.None,
    };

    /// <summary>按类型推断数值编辑器的最小/最大值与小数位。</summary>
    private static (decimal Min, decimal Max, int Places) ResolveNumericRange(AddressKind kind) => kind switch
    {
        AddressKind.Int16 => (short.MinValue, short.MaxValue, 0),
        AddressKind.UInt16 => (0, ushort.MaxValue, 0),
        AddressKind.Int32 => (int.MinValue, int.MaxValue, 0),
        AddressKind.UInt32 => (0, uint.MaxValue, 0),
        AddressKind.Float => (decimal.MinValue, decimal.MaxValue, 10),
        AddressKind.Double => (decimal.MinValue, decimal.MaxValue, 10),
        _ => (0, 0, 0),
    };

    private static string ResolveAccessKey(AddressAccess access) => access switch
    {
        AddressAccess.Write => "DWF_Plc_AccessWrite",
        AddressAccess.ReadWrite => "DWF_Plc_AccessReadWrite",
        AddressAccess.Read => "DWF_Plc_AccessRead",
        _ => "DWF_Plc_AccessNone",
    };
}
