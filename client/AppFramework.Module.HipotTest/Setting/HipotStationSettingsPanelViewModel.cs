// ============================================================================
//  文件：HipotStationSettingsPanelViewModel.cs
//  说明：需求4（工位设置下沉模块）——绝缘耐压工位设置面板 ViewModel。
//
//  职责：
//    · 实现宿主 IStationSettingsPanel：把 ModuleSectionJson 反序列化为
//      HipotStationSection 供面板编辑，保存时序列化回写；
//    · 向面板 XAML 暴露 Hardware（宿主硬件绑定面），面板用宿主共享模板
//      StationHardwareBindingTemplate 渲染通用硬件行——本模块能力声明已把
//      采集器/PLC/图表屏蔽，模板实际只显示仪器绑定行，无需模块自己判断显隐；
//    · 提供本模块专属参数与校验。
//
//  为何放非 UI 工程：模块逻辑工程无 ReactiveUI/WPF 依赖，面板 VM 可被模块自身
//  单测直接引用（UI 工程 TFM 带 Windows SDK，测试工程无法引用）。
// ============================================================================

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;

namespace AppFramework.Module.HipotTest.Setting;

/// <summary>
/// 绝缘耐压工位设置面板 ViewModel（需求4）：通用硬件行交宿主共享模板渲染，
/// 模块专属参数（测试模式/电压电流上限/升压时间）自行渲染并序列化进
/// <see cref="StationHardwareConfig.ModuleSectionJson"/>。
/// </summary>
public sealed class HipotStationSettingsPanelViewModel : INotifyPropertyChanged, IStationSettingsPanel
{
    /// <summary>出厂默认段：同时作为空段/损坏段回退与字段初始值来源</summary>
    private static readonly HipotStationSection Defaults = new();

    private Action? _changed;
    private bool _isAcMode = Defaults.IsAcMode;
    private double _voltageLimitKv = Defaults.VoltageLimitKv;
    private double _currentLimitMa = Defaults.CurrentLimitMa;
    private int _rampUpSeconds = Defaults.RampUpSeconds;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 宿主硬件绑定面（由 <see cref="Load"/> 注入）。面板 XAML 直接把它交给
    /// 宿主共享模板 <c>StationHardwareBindingTemplate</c> 渲染硬件行。
    /// </summary>
    public IStationHardwareBinding Hardware { get; private set; } = null!;

    /// <summary>交流耐压模式（false = 直流）</summary>
    public bool IsAcMode
    {
        get => _isAcMode;
        set => Set(ref _isAcMode, value);
    }

    /// <summary>电压上限（kV）</summary>
    public double VoltageLimitKv
    {
        get => _voltageLimitKv;
        set => Set(ref _voltageLimitKv, value);
    }

    /// <summary>电流上限（mA）</summary>
    public double CurrentLimitMa
    {
        get => _currentLimitMa;
        set => Set(ref _currentLimitMa, value);
    }

    /// <summary>升压时间（秒）</summary>
    public int RampUpSeconds
    {
        get => _rampUpSeconds;
        set => Set(ref _rampUpSeconds, value);
    }

    /// <inheritdoc />
    public void Load(StationHardwareConfig config, IStationHardwareBinding hardware, Action changed)
    {
        Hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _changed = changed;

        HipotStationSection section = Parse(config?.ModuleSectionJson);
        // 载入期直接落字段：避免逐属性赋值把「打开面板」误判成用户改动
        _isAcMode = section.IsAcMode;
        _voltageLimitKv = section.VoltageLimitKv;
        _currentLimitMa = section.CurrentLimitMa;
        _rampUpSeconds = section.RampUpSeconds;

        Raise(nameof(Hardware));
        Raise(nameof(IsAcMode));
        Raise(nameof(VoltageLimitKv));
        Raise(nameof(CurrentLimitMa));
        Raise(nameof(RampUpSeconds));
    }

    /// <inheritdoc />
    /// <remarks>只改写 <see cref="StationHardwareConfig.ModuleSectionJson"/>，
    /// 其余字段（含宿主将来新增的字段）原样保留。</remarks>
    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);

        target.ModuleSectionJson = JsonSerializer.Serialize(new HipotStationSection
        {
            IsAcMode = IsAcMode,
            VoltageLimitKv = VoltageLimitKv,
            CurrentLimitMa = CurrentLimitMa,
            RampUpSeconds = RampUpSeconds,
        });
        return target;
    }

    /// <inheritdoc />
    /// <remarks>UI 控件的上下限已挡掉绝大多数越界；此处兜住程序化赋值/损坏配置，
    /// 返回的错误文案由宿主聚合后阻断保存。</remarks>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];

        if (VoltageLimitKv <= 0 || VoltageLimitKv > 20)
        {
            errors.Add(RangeError(nameof(VoltageLimitKv), "HSW_Hipot_VoltageLimit"));
        }
        if (CurrentLimitMa <= 0 || CurrentLimitMa > 100)
        {
            errors.Add(RangeError(nameof(CurrentLimitMa), "HSW_Hipot_CurrentLimit"));
        }
        if (RampUpSeconds <= 0 || RampUpSeconds > 300)
        {
            errors.Add(RangeError(nameof(RampUpSeconds), "HSW_Hipot_RampUp"));
        }

        return errors;
    }

    /// <summary>解析模块段：空串/缺失/损坏(json 非法) 一律回退出厂默认，不阻断设置页打开。</summary>
    private static HipotStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new HipotStationSection();
        }

        try
        {
            return JsonSerializer.Deserialize<HipotStationSection>(json) ?? new HipotStationSection();
        }
        catch (JsonException)
        {
            return new HipotStationSection();
        }
    }

    /// <summary>拼装一条越界提示（字段名走本地化，属性名保留便于现场定位）。</summary>
    private static string RangeError(string propertyName, string fieldKey) => string.Format(
        LanguageManager.Instance["HSW_ModulePanelRangeError"],
        LanguageManager.Instance[fieldKey],
        propertyName);

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        Raise(propertyName);
        _changed?.Invoke();
    }

    private void Raise(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
