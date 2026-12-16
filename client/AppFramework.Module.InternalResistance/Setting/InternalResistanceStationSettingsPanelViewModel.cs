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

    /// <summary>PLC DM 起始地址（本工位握手块基址）</summary>
    public int AddressStart
    {
        get => Sub.AddressStart;
        set
        {
            int address = Math.Clamp(value, 0, 60000);
            if (address == Sub.AddressStart) return;
            Sub.AddressStart = address;
            Raise();
            NotifyChanged();
        }
    }

    /// <summary>本侧第一个测量通道号</summary>
    public int FirstChannel
    {
        get => Sub.FirstChannel;
        set
        {
            int channel = Math.Clamp(value, 1, MaxChannelCount);
            if (channel == Sub.FirstChannel) return;
            Sub.FirstChannel = channel;
            Raise();
            NotifyChanged();
        }
    }

    /// <summary>本侧通道数</summary>
    public int ChannelCount
    {
        get => Sub.ChannelCount;
        set
        {
            int count = Math.Clamp(value, 1, MaxChannelCount);
            if (count == Sub.ChannelCount) return;
            Sub.ChannelCount = count;
            Raise();
            NotifyChanged();
        }
    }

    private InternalResistanceSubStation Sub => EnsureSingleSubStation(Section);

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
            EnsureSingleSubStation(Section);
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
        Raise(nameof(AddressStart));
        Raise(nameof(FirstChannel));
        Raise(nameof(ChannelCount));
    }

    /// <inheritdoc />
    /// <remarks>只改写 <see cref="StationHardwareConfig.ModuleSectionJson"/>，
    /// 其余字段（含宿主将来新增的字段）原样保留。</remarks>
    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);

        EnsureSingleSubStation(Section);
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

    private static InternalResistanceSubStation EnsureSingleSubStation(InternalResistanceStationSection section)
    {
        section.SubStations ??= InternalResistanceSubStation.CreateDefaults();
        if (section.SubStations.Count == 0) section.SubStations.AddRange(InternalResistanceSubStation.CreateDefaults());
        InternalResistanceSubStation sub = section.SubStations.FirstOrDefault(s => s.Enabled) ?? section.SubStations[0];
        sub.Enabled = true;
        if (section.SubStations.Count != 1 || !ReferenceEquals(section.SubStations[0], sub))
        {
            section.SubStations.Clear();
            section.SubStations.Add(sub);
        }
        return sub;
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
