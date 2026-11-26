// ============================================================================
//  文件：TorqueStationSettingsPanelViewModel.cs
//  说明：需求4（工位设置下沉模块）——扭力测试工位设置面板 ViewModel。
//
//  职责：
//    · 实现宿主 IStationSettingsPanel：把 ModuleSectionJson 反序列化为
//      TorqueStationSection 供面板编辑，保存时序列化回写；
//    · 向面板 XAML 暴露 Hardware（宿主硬件绑定面），面板用宿主共享模板
//      StationHardwareBindingTemplate 渲染采集器/通道/PLC/扫码枪/图表外观行；
//    · 提供本模块专属参数（单位/测试前归零/判定上下限）与校验。
//
//  为何放非 UI 工程：模块逻辑工程无 ReactiveUI/WPF 依赖，面板 VM 可被模块自身
//  单测直接引用（UI 工程 TFM 带 Windows SDK，测试工程无法引用）。
//  遵 R1 模块隔离：与 Hipot/VirtualPosition 面板刻意重复实现，不提取公共基类。
// ============================================================================

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;

namespace AppFramework.Module.TorqueTest.Setting;

/// <summary>
/// 扭力测试工位设置面板 ViewModel（需求4）：通用硬件行交宿主共享模板渲染，
/// 模块专属参数自行渲染并序列化进 <see cref="StationHardwareConfig.ModuleSectionJson"/>。
/// </summary>
public sealed class TorqueStationSettingsPanelViewModel : INotifyPropertyChanged, IStationSettingsPanel
{
    /// <summary>出厂默认段：同时作为空段/损坏段回退与字段初始值来源</summary>
    private static readonly TorqueStationSection Defaults = new();

    private Action? _changed;
    private string _unit = Defaults.Unit;
    private bool _zeroBeforeTest = Defaults.ZeroBeforeTest;
    private double _upperLimit = Defaults.UpperLimit;
    private double _lowerLimit = Defaults.LowerLimit;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 宿主硬件绑定面（由 <see cref="Load"/> 注入）。面板 XAML 直接把它交给
    /// 宿主共享模板 <c>StationHardwareBindingTemplate</c> 渲染硬件行。
    /// </summary>
    public IStationHardwareBinding Hardware { get; private set; } = null!;

    /// <summary>可选扭矩单位（下拉候选项；<see cref="Unit"/> 不在此列表时回退首项）</summary>
    public IReadOnlyList<string> Units { get; } = ["N·m", "kgf·cm", "lbf·in"];

    /// <summary>扭矩显示/判定单位</summary>
    public string Unit
    {
        get => _unit;
        set => Set(ref _unit, string.IsNullOrEmpty(value) ? Units[0] : value);
    }

    /// <summary>测试前自动归零</summary>
    public bool ZeroBeforeTest
    {
        get => _zeroBeforeTest;
        set => Set(ref _zeroBeforeTest, value);
    }

    /// <summary>判定上限</summary>
    public double UpperLimit
    {
        get => _upperLimit;
        set => Set(ref _upperLimit, value);
    }

    /// <summary>判定下限</summary>
    public double LowerLimit
    {
        get => _lowerLimit;
        set => Set(ref _lowerLimit, value);
    }

    /// <inheritdoc />
    public void Load(StationHardwareConfig config, IStationHardwareBinding hardware, Action changed)
    {
        Hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _changed = changed;

        TorqueStationSection section = Parse(config?.ModuleSectionJson);
        // 载入期直接落字段：避免逐属性赋值把「打开面板」误判成用户改动
        _unit = Units.Contains(section.Unit) ? section.Unit : Units[0];
        _zeroBeforeTest = section.ZeroBeforeTest;
        _upperLimit = section.UpperLimit;
        _lowerLimit = section.LowerLimit;

        Raise(nameof(Hardware));
        Raise(nameof(Unit));
        Raise(nameof(ZeroBeforeTest));
        Raise(nameof(UpperLimit));
        Raise(nameof(LowerLimit));
    }

    /// <inheritdoc />
    /// <remarks>只改写 <see cref="StationHardwareConfig.ModuleSectionJson"/>，
    /// 其余字段（含宿主将来新增的字段）原样保留。</remarks>
    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);

        target.ModuleSectionJson = JsonSerializer.Serialize(new TorqueStationSection
        {
            Unit = Unit,
            ZeroBeforeTest = ZeroBeforeTest,
            UpperLimit = UpperLimit,
            LowerLimit = LowerLimit,
        });
        return target;
    }

    /// <inheritdoc />
    /// <remarks>UI 控件的上下限已挡掉越界；此处兜住程序化赋值/损坏配置。
    /// 下限大于上限属跨字段冲突，无法用 <c>ConfigRange</c> 表达，必须在此拦截。</remarks>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];

        if (LowerLimit > UpperLimit)
        {
            errors.Add(string.Format(
                LanguageManager.Instance["HSW_ModulePanelLimitOrderError"],
                LanguageManager.Instance["HSW_Torque_LowerLimit"],
                LanguageManager.Instance["HSW_Torque_UpperLimit"]));
        }

        return errors;
    }

    /// <summary>解析模块段：空串/缺失/损坏(json 非法) 一律回退出厂默认，不阻断设置页打开。</summary>
    private static TorqueStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new TorqueStationSection();
        }

        try
        {
            return JsonSerializer.Deserialize<TorqueStationSection>(json) ?? new TorqueStationSection();
        }
        catch (JsonException)
        {
            return new TorqueStationSection();
        }
    }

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
