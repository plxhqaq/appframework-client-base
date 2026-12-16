// ============================================================================
//  文件：InternalResistanceStationSettingsPanelViewModel.cs
//  说明：需求4（工位设置下沉模块）——内腔电阻工位设置面板 ViewModel（逻辑层，无 WPF）。
//
//  职责：
//    · 实现宿主 IStationSettingsPanel：把 ModuleSectionJson 反序列化为
//      InternalResistanceStationSection 供面板编辑，保存时序列化回写；只改写
//      ModuleSectionJson，其余工位字段原样保留；
//    · 子站行（名称/地址块/通道窗口/启用）直接读写段实例，编辑即时生效；
//    · 地址块与通道窗口一律由本面板显式配置，绝不从工位号推导（全局约束 1）。
//
//  为何放非 UI 工程：模块逻辑工程无 WPF 依赖，面板 VM 可被模块自身单测直接引用。
//  遵 R1 模块隔离：与 Hipot/Torque 面板刻意重复实现，不提取公共基类。
// ============================================================================

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Setting;

/// <summary>工位设置面板：子站地址块/通道窗口/条码长度/重测次数。</summary>
public sealed class InternalResistanceStationSettingsPanelViewModel : INotifyPropertyChanged, IStationSettingsPanel
{
    /// <summary>通道上限（与档案段 ChannelCount 的 ConfigRange 上限一致）</summary>
    internal const int MaxChannelCount = 16;

    /// <summary>
    /// 面板拿不到档案实例：用 16 通道（物理上限）的出厂默认段只做「地址块/通道窗口」校验；
    /// 限值、通道总数等档案项由启动时 TestingState 用真实档案再校验。
    /// </summary>
    private static readonly InternalResistanceProfileSection ValidationProfile = new()
    {
        ChannelCount = MaxChannelCount,
        Channels = InternalResistanceProfileSection.CreateDefaultChannels(MaxChannelCount)
    };

    /// <summary>出厂默认子站：新增行取地址/通道默认值的口径来源（只读，避免与模型默认值漂移）</summary>
    private static readonly InternalResistanceSubStation Defaults = new();

    private Action? _changed;
    private InternalResistanceStationSection _section = new();
    private bool _suppressChanged;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>宿主硬件绑定面（面板上半部复用共享模板渲染通用硬件行）</summary>
    public IStationHardwareBinding Hardware { get; private set; } = null!;

    /// <summary>工位段（面板全部字段的读写落点）</summary>
    public InternalResistanceStationSection Section
    {
        get => _section;
        private set
        {
            _section = value;
            Raise(nameof(Section));
        }
    }

    /// <summary>子站行（与 <see cref="Section"/> 的 SubStations 下标一一对应）</summary>
    public ObservableCollection<InternalResistanceSubStationRowViewModel> SubStations { get; } = [];

    /// <summary>条码有效长度</summary>
    public int BarcodeLength
    {
        get => Section.BarcodeLength;
        set
        {
            int length = Math.Clamp(value, 1, 24);
            if (length == Section.BarcodeLength)
            {
                return;
            }

            Section.BarcodeLength = length;
            Raise();
            NotifyChanged();
        }
    }

    /// <summary>NG 后自动重测次数</summary>
    public int NgRetryCount
    {
        get => Section.NgRetryCount;
        set
        {
            int count = Math.Clamp(value, 0, 10);
            if (count == Section.NgRetryCount)
            {
                return;
            }

            Section.NgRetryCount = count;
            Raise();
            NotifyChanged();
        }
    }

    public string PlcHeartbeatReadAddress
    {
        get => Section.PlcHeartbeatReadAddress;
        set
        {
            string address = value ?? string.Empty;
            if (string.Equals(address, Section.PlcHeartbeatReadAddress, StringComparison.Ordinal))
            {
                return;
            }

            Section.PlcHeartbeatReadAddress = address;
            Raise();
            NotifyChanged();
        }
    }

    public string PlcHeartbeatWriteAddress
    {
        get => Section.PlcHeartbeatWriteAddress;
        set
        {
            string address = value ?? string.Empty;
            if (string.Equals(address, Section.PlcHeartbeatWriteAddress, StringComparison.Ordinal))
            {
                return;
            }

            Section.PlcHeartbeatWriteAddress = address;
            Raise();
            NotifyChanged();
        }
    }

    public int PlcHeartbeatPeriodMs
    {
        get => Section.PlcHeartbeatPeriodMs;
        set
        {
            int period = Math.Clamp(value, 100, 60000);
            if (period == Section.PlcHeartbeatPeriodMs)
            {
                return;
            }

            Section.PlcHeartbeatPeriodMs = period;
            Raise();
            NotifyChanged();
        }
    }

    public int PlcHeartbeatTimeoutMs
    {
        get => Section.PlcHeartbeatTimeoutMs;
        set
        {
            int timeout = Math.Clamp(value, 100, 120000);
            if (timeout == Section.PlcHeartbeatTimeoutMs)
            {
                return;
            }

            Section.PlcHeartbeatTimeoutMs = timeout;
            Raise();
            NotifyChanged();
        }
    }

    /// <inheritdoc />
    /// <remarks><paramref name="hardware"/> 为宿主硬件绑定面，面板上半部复用宿主共享模板渲染通用硬件行。
    /// 载入期抑制 <c>changed</c> 回调：打开面板不算用户改动，不得让宿主立即呈「未保存」。</remarks>
    public void Load(StationHardwareConfig config, IStationHardwareBinding hardware, Action changed)
    {
        ArgumentNullException.ThrowIfNull(config);
        Hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _changed = changed;
        _suppressChanged = true;

        try
        {
            Section = InternalResistanceStationSectionSerializer.Parse(config.ModuleSectionJson);
            SubStations.Clear();
            foreach (InternalResistanceSubStation subStation in Section.SubStations)
            {
                SubStations.Add(new InternalResistanceSubStationRowViewModel(subStation, NotifyChanged));
            }
        }
        finally
        {
            // 载入期抑制必须在异常路径上也复位：否则订阅者抛一次异常就永久吞掉后续脏标记
            _suppressChanged = false;
        }

        Raise(nameof(Hardware));
        Raise(nameof(BarcodeLength));
        Raise(nameof(NgRetryCount));
        Raise(nameof(PlcHeartbeatReadAddress));
        Raise(nameof(PlcHeartbeatWriteAddress));
        Raise(nameof(PlcHeartbeatPeriodMs));
        Raise(nameof(PlcHeartbeatTimeoutMs));
    }

    /// <inheritdoc />
    /// <remarks>只改写 <see cref="StationHardwareConfig.ModuleSectionJson"/>，
    /// 其余字段（含宿主将来新增的字段）原样保留。</remarks>
    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);

        target.ModuleSectionJson = InternalResistanceStationSectionSerializer.Serialize(Section);
        return target;
    }

    /// <inheritdoc />
    /// <remarks>返回的是本地化后的提示文字（资源键来自 <see cref="InternalResistanceSectionValidator"/>；
    /// 缺键时回退键名，不在此处硬编码文案）；宿主聚合后阻断保存。</remarks>
    public IReadOnlyList<string> Validate()
    {
        return
        [
            .. InternalResistanceSectionValidator.ValidateStation(Section, ValidationProfile)
                .Select(error => string.Format(Text(error.Key), error.Member))
        ];
    }

    /// <summary>追加一个子站行：地址块接在已用最大地址之后，通道窗口接在已用最大通道之后，避免默认值即冲突。</summary>
    public InternalResistanceSubStationRowViewModel AddSubStation()
    {
        int addressStart = SubStations.Count == 0
            ? Defaults.AddressStart
            : SubStations.Max(row => row.AddressStart) + InternalResistanceSectionValidator.PlcBlockWords;
        int firstChannel = SubStations.Count == 0
            ? Defaults.FirstChannel
            : Math.Clamp(SubStations.Max(row => row.FirstChannel + row.ChannelCount - 1) + 1, 1, MaxChannelCount);

        InternalResistanceSubStation subStation = new()
        {
            Name = CreateStationName(),
            AddressStart = Math.Clamp(addressStart, 0, 60000),
            FirstChannel = firstChannel,
            ChannelCount = Math.Clamp(Defaults.ChannelCount, 1, MaxChannelCount - firstChannel + 1)
        };

        Section.SubStations.Add(subStation);
        InternalResistanceSubStationRowViewModel row = new(subStation, NotifyChanged);
        SubStations.Add(row);
        NotifyChanged();
        return row;
    }

    /// <summary>移除指定子站行（至少保留一行，避免面板无可编辑子站）；返回是否已移除。</summary>
    public bool RemoveSubStation(InternalResistanceSubStationRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        int index = SubStations.IndexOf(row);
        if (index < 0 || SubStations.Count <= 1)
        {
            return false;
        }

        SubStations.RemoveAt(index);
        Section.SubStations.RemoveAt(index);
        NotifyChanged();
        return true;
    }

    /// <summary>生成不重名的默认子站名（S1/S2/…；操作人员可在面板改名）。</summary>
    private string CreateStationName()
    {
        int index = 1;
        while (SubStations.Any(row => string.Equals(row.Name, $"S{index}", StringComparison.OrdinalIgnoreCase)))
        {
            index++;
        }

        return $"S{index}";
    }

    /// <summary>统一的标脏出口：载入期（<see cref="Load"/>）抑制，其余真实编辑一律上报。</summary>
    private void NotifyChanged()
    {
        if (_suppressChanged)
        {
            return;
        }

        _changed?.Invoke();
    }

    /// <summary>取资源文字；缺键回退键名（探测型取值，不触发漏配告警）。</summary>
    private static string Text(string key) => LanguageManager.Instance.TryGet(key) ?? key;

    private void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>子站行：属性直接写回工位段里的 <see cref="InternalResistanceSubStation"/> 实例。</summary>
public sealed class InternalResistanceSubStationRowViewModel(
    InternalResistanceSubStation model,
    Action changed) : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>子站显示名（也是测试侧的标识，故要求非空且不重名）</summary>
    public string Name
    {
        get => model.Name;
        set
        {
            string name = value ?? string.Empty;
            if (string.Equals(name, model.Name, StringComparison.Ordinal))
            {
                return;
            }

            model.Name = name;
            Raise();
            changed();
        }
    }

    /// <summary>PLC DM 起始地址（本子站握手块基址，块宽固定 32 字）</summary>
    public int AddressStart
    {
        get => model.AddressStart;
        set => SetModelValue(Math.Clamp(value, 0, 60000), v => model.AddressStart = v, model.AddressStart);
    }

    /// <summary>本侧第一个测量通道号</summary>
    public int FirstChannel
    {
        get => model.FirstChannel;
        set => SetModelValue(Math.Clamp(value, 1, InternalResistanceStationSettingsPanelViewModel.MaxChannelCount), v => model.FirstChannel = v, model.FirstChannel);
    }

    /// <summary>本侧通道数（窗口 = FirstChannel 起连续 ChannelCount 个）</summary>
    public int ChannelCount
    {
        get => model.ChannelCount;
        set => SetModelValue(Math.Clamp(value, 1, InternalResistanceStationSettingsPanelViewModel.MaxChannelCount), v => model.ChannelCount = v, model.ChannelCount);
    }

    /// <summary>是否启用本子站</summary>
    public bool Enabled
    {
        get => model.Enabled;
        set => SetModelValue(value, v => model.Enabled = v, model.Enabled);
    }

    private void SetModelValue<T>(T value, Action<T> assign, T current, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        assign(value);
        Raise(propertyName);
        changed();
    }

    private void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
