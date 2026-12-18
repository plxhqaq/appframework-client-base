// ============================================================================
//  文件：InternalResistanceProfileSectionEditorViewModel.cs
//  说明：内腔电阻档案段编辑器 ViewModel（逻辑层，无 WPF）。
//
//  职责：
//    · 实现宿主 IProfileSectionEditor：承载一个 InternalResistanceProfileSection
//      实例，各可绑定属性直接读写该实例，变更经宿主注入的 changed 回调标脏；
//    · 通道数变更时同步扩缩通道行与段内通道列表（新增通道取模型出厂默认限值）；
//    · 宿主仅经契约载入/取回段实例，不认识本模块私有字段（依赖倒置）。
//
//  为何放非 UI 工程：模块逻辑工程无 WPF 依赖，编辑器 VM 可被模块自身单测直接引用。
// ============================================================================

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.InternalResistance.Setting;

/// <summary>档案段编辑器：比较器模式/扫描模式/触发超时/通道总数/每通道限值。</summary>
public sealed class InternalResistanceProfileSectionEditorViewModel : INotifyPropertyChanged, IProfileSectionEditor
{
    private const int MinChannelCount = 1;
    private const int MaxChannelCount = 16;

    /// <summary>出厂默认段：同时作为空段回退与字段初始值来源</summary>
    private static readonly InternalResistanceProfileSection Defaults = new();

    private Action? _changed;
    private InternalResistanceProfileSection _section = new();
    private string _comparatorMode = Defaults.ComparatorMode;
    private bool _comparatorEnabled = Defaults.ComparatorEnabled;
    private bool _forceScanMode = Defaults.ForceScanMode;
    private int _triggerTimeoutMs = Defaults.TriggerTimeoutMs;
    private int _ngRetryCount = Defaults.NgRetryCount;
    private int _channelCount = Defaults.ChannelCount;
    private string _displayUnit = Defaults.DisplayUnit;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <inheritdoc />
    public IModuleProfileSection? Section => _section;

    /// <summary>通道行（按通道号升序；编辑直接落到段内通道实例）</summary>
    public ObservableCollection<InternalResistanceChannelRowViewModel> Channels { get; } = [];

    /// <summary>比较器模式候选项（仪表协议取值：ATOL 绝对值 / PTOL 百分比 / ABS 绝对偏差）</summary>
    public IReadOnlyList<string> ComparatorModes { get; } = ["ATOL", "PTOL", "ABS"];

    /// <summary>显示单位候选项（固定档位）</summary>
    public IReadOnlyList<string> DisplayUnits => InternalResistanceUnits.Units;

    /// <summary>比较器模式（空值/空白回退出厂默认）</summary>
    public string ComparatorMode
    {
        get => _comparatorMode;
        set
        {
            string mode = string.IsNullOrWhiteSpace(value)
                ? Defaults.ComparatorMode
                : value.Trim().ToUpperInvariant();
            SetField(ref _comparatorMode, mode, v => _section.ComparatorMode = v);
        }
    }

    /// <summary>仪表比较器开关（默认关闭；只影响仪表返回格式，判定始终由软件执行）</summary>
    public bool ComparatorEnabled
    {
        get => _comparatorEnabled;
        set => SetField(ref _comparatorEnabled, value, v => _section.ComparatorEnabled = v);
    }

    /// <summary>显示单位（切换时把各通道范围串与 legacy 限值按比例换算到新单位）</summary>
    public string DisplayUnit
    {
        get => _displayUnit;
        set
        {
            string unit = InternalResistanceUnits.Normalize(value);
            if (string.Equals(_displayUnit, unit, StringComparison.Ordinal))
            {
                return;
            }

            string from = InternalResistanceUnits.Normalize(_section.DisplayUnit);
            foreach (InternalResistanceChannelRowViewModel row in Channels)
            {
                row.ConvertUnit(from, unit);
            }
            _displayUnit = unit;
            _section.DisplayUnit = unit;
            Raise();
            NotifyChanged();
        }
    }

    /// <summary>测试前切换为扫描模式（SYST:MEASMODE SCAN）</summary>
    public bool ForceScanMode
    {
        get => _forceScanMode;
        set => SetField(ref _forceScanMode, value, v => _section.ForceScanMode = v);
    }

    /// <summary>单次触发超时（毫秒）</summary>
    public int TriggerTimeoutMs
    {
        get => _triggerTimeoutMs;
        set => SetField(ref _triggerTimeoutMs, Math.Clamp(value, 1000, 120000), v => _section.TriggerTimeoutMs = v);
    }

    /// <summary>NG 重测次数</summary>
    public int NgRetryCount
    {
        get => _ngRetryCount;
        set => SetField(ref _ngRetryCount, Math.Clamp(value, 0, 10), v => _section.NgRetryCount = v);
    }

    /// <summary>通道总数（变更时同步扩缩通道行与段内通道列表）</summary>
    public int ChannelCount
    {
        get => _channelCount;
        set
        {
            int count = Math.Clamp(value, MinChannelCount, MaxChannelCount);
            if (count == _channelCount)
            {
                return;
            }

            _channelCount = count;
            _section.ChannelCount = count;
            ResizeChannels();
            Raise();
            NotifyChanged();
        }
    }

    /// <inheritdoc />
    /// <remarks>换段发生在绑定建立前（宿主每次进入编辑区新建本实例后调用一次），
    /// 故此处直接落字段而不再逐属性赋值，避免把「载入」误判成用户改动。</remarks>
    public void Load(IModuleProfileSection? section, Action changed)
    {
        _changed = changed;
        _section = section as InternalResistanceProfileSection ?? new InternalResistanceProfileSection();
        _comparatorMode = _section.ComparatorMode;
        _comparatorEnabled = _section.ComparatorEnabled;
        _forceScanMode = _section.ForceScanMode;
        _triggerTimeoutMs = _section.TriggerTimeoutMs;
        _ngRetryCount = _section.NgRetryCount;
        _channelCount = _section.ChannelCount;
        _displayUnit = InternalResistanceUnits.Normalize(_section.DisplayUnit);

        Channels.Clear();
        foreach (InternalResistanceChannelConfig channel in _section.Channels.OrderBy(c => c.ChannelId))
        {
            Channels.Add(new InternalResistanceChannelRowViewModel(channel, NotifyChanged));
        }

        Raise(nameof(ComparatorMode));
        Raise(nameof(ComparatorEnabled));
        Raise(nameof(ForceScanMode));
        Raise(nameof(TriggerTimeoutMs));
        Raise(nameof(NgRetryCount));
        Raise(nameof(ChannelCount));
        Raise(nameof(DisplayUnit));
    }

    /// <summary>按通道总数扩缩：新增通道取模型出厂默认（CH{id} / 0~1000 / 启用），多余通道连同行一并移除。</summary>
    private void ResizeChannels()
    {
        while (Channels.Count < _channelCount)
        {
            InternalResistanceChannelConfig channel = CreateDefaultChannel(Channels.Count + 1);
            _section.Channels.Add(channel);
            Channels.Add(new InternalResistanceChannelRowViewModel(channel, NotifyChanged));
        }

        while (Channels.Count > _channelCount)
        {
            int channelId = Channels[^1].ChannelId;
            Channels.RemoveAt(Channels.Count - 1);
            _section.Channels.RemoveAll(c => c.ChannelId == channelId);
        }
    }

    /// <summary>新增通道的出厂默认：复用模型工厂，避免标签/限值与 <see cref="InternalResistanceProfileSection"/> 漂移。</summary>
    private static InternalResistanceChannelConfig CreateDefaultChannel(int channelId) =>
        InternalResistanceProfileSection.CreateDefaultChannels(channelId)[^1];

    private void SetField<T>(ref T field, T value, Action<T> assign, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        assign(value);
        Raise(propertyName);
        NotifyChanged();
    }

    private void NotifyChanged() => _changed?.Invoke();

    private void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>通道行：属性直接写回档案段的 <see cref="InternalResistanceChannelConfig"/> 实例。</summary>
public sealed class InternalResistanceChannelRowViewModel(
    InternalResistanceChannelConfig model,
    Action changed) : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>通道号（随档案段生成，编辑器内只读）</summary>
    public int ChannelId => model.ChannelId;

    /// <summary>通道名称（默认 CH{n}）</summary>
    public string Label
    {
        get => model.Label;
        set => SetModelValue(value ?? string.Empty, v => model.Label = v, model.Label);
    }

    /// <summary>OK 判定范围串（格式同框架 RangeCollection，如 [0,1000] 或 [0,100];[200,300]）</summary>
    public string RangeText
    {
        get => model.RangeText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(model.RangeText, text, StringComparison.Ordinal))
            {
                return;
            }

            model.RangeText = text;
            SyncLegacyLimits(text);
            Raise(nameof(RangeText));
            changed();
        }
    }

    /// <summary>显示单位切换时按比例换算范围串与 legacy 限值。</summary>
    public void ConvertUnit(string fromUnit, string toUnit)
    {
        if (string.Equals(fromUnit, toUnit, StringComparison.Ordinal))
        {
            return;
        }

        string converted = InternalResistanceUnits.ConvertRangeText(model.RangeText, fromUnit, toUnit);
        if (!string.Equals(converted, model.RangeText, StringComparison.Ordinal))
        {
            model.RangeText = converted;
            Raise(nameof(RangeText));
        }

        double ratio = InternalResistanceUnits.FactorToBase(fromUnit) / InternalResistanceUnits.FactorToBase(toUnit);
        if (model.LowerLimit is { } lower && double.IsFinite(lower))
        {
            model.LowerLimit = lower * ratio;
        }
        if (model.UpperLimit is { } upper && double.IsFinite(upper))
        {
            model.UpperLimit = upper * ratio;
        }
        changed();
    }

    private void SyncLegacyLimits(string text)
    {
        RangeCollection range = RangeCollection.Parse(text);
        if (range.IsEmpty || range.Segments.Count != 1)
        {
            return;
        }

        var segment = range.Segments[0];
        if (!double.IsFinite(segment.Low) || !double.IsFinite(segment.High))
        {
            return;
        }

        model.LowerLimit = segment.Low;
        model.UpperLimit = segment.High;
    }

    /// <summary>线性校正比例系数 K：最终值 = |读数| × K + B</summary>
    public double CorrectionK
    {
        get => model.CorrectionK;
        set => SetModelValue(value, v => model.CorrectionK = v, model.CorrectionK);
    }

    /// <summary>线性校正偏移量 B</summary>
    public double CorrectionB
    {
        get => model.CorrectionB;
        set => SetModelValue(value, v => model.CorrectionB = v, model.CorrectionB);
    }

    /// <summary>是否参与测试/判定</summary>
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
