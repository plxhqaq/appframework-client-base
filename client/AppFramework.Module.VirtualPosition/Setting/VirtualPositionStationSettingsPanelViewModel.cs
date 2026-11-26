// ============================================================================
//  文件：VirtualPositionStationSettingsPanelViewModel.cs
//  说明：需求4（工位设置下沉模块）——虚位测试工位设置面板 ViewModel。
//
//  职责：
//    · 实现宿主 IStationSettingsPanel：把 ModuleSectionJson 反序列化为
//      VirtualPositionStationSection 供面板编辑，保存时序列化回写；
//    · 向面板 XAML 暴露 Hardware（宿主硬件绑定面），面板用宿主共享模板
//      StationHardwareBindingTemplate 渲染采集器/通道/PLC/扫码枪/图表外观行；
//    · 提供本模块专属参数（单位/机械原点偏移/公差带）与校验。
//
//  为何放非 UI 工程：模块逻辑工程无 ReactiveUI/WPF 依赖，面板 VM 可被模块自身
//  单测直接引用（UI 工程 TFM 带 Windows SDK，测试工程无法引用）。
//  遵 R1 模块隔离：与 Hipot/Torque 面板刻意重复实现，不提取公共基类。
// ============================================================================

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;

namespace AppFramework.Module.VirtualPosition.Setting;

/// <summary>
/// 虚位测试工位设置面板 ViewModel（需求4）：通用硬件行交宿主共享模板渲染，
/// 模块专属参数自行渲染并序列化进 <see cref="StationHardwareConfig.ModuleSectionJson"/>。
/// </summary>
public sealed class VirtualPositionStationSettingsPanelViewModel : INotifyPropertyChanged, IStationSettingsPanel
{
    /// <summary>出厂默认段：同时作为空段/损坏段回退与字段初始值来源</summary>
    private static readonly VirtualPositionStationSection Defaults = new();

    private Action? _changed;
    private string _unit = Defaults.Unit;
    private double _mechanicalOriginOffset = Defaults.MechanicalOriginOffset;
    private double _toleranceUpper = Defaults.ToleranceUpper;
    private double _toleranceLower = Defaults.ToleranceLower;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 宿主硬件绑定面（由 <see cref="Load"/> 注入）。面板 XAML 直接把它交给
    /// 宿主共享模板 <c>StationHardwareBindingTemplate</c> 渲染硬件行。
    /// </summary>
    public IStationHardwareBinding Hardware { get; private set; } = null!;

    /// <summary>可选位移单位（下拉候选项；<see cref="Unit"/> 不在此列表时回退首项）</summary>
    public IReadOnlyList<string> Units { get; } = ["mm", "cm"];

    /// <summary>位移显示/判定单位</summary>
    public string Unit
    {
        get => _unit;
        set => Set(ref _unit, string.IsNullOrEmpty(value) ? Units[0] : value);
    }

    /// <summary>机械原点偏移</summary>
    public double MechanicalOriginOffset
    {
        get => _mechanicalOriginOffset;
        set => Set(ref _mechanicalOriginOffset, value);
    }

    /// <summary>公差上限</summary>
    public double ToleranceUpper
    {
        get => _toleranceUpper;
        set => Set(ref _toleranceUpper, value);
    }

    /// <summary>公差下限</summary>
    public double ToleranceLower
    {
        get => _toleranceLower;
        set => Set(ref _toleranceLower, value);
    }

    /// <inheritdoc />
    public void Load(StationHardwareConfig config, IStationHardwareBinding hardware, Action changed)
    {
        Hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _changed = changed;

        VirtualPositionStationSection section = Parse(config?.ModuleSectionJson);
        // 载入期直接落字段：避免逐属性赋值把「打开面板」误判成用户改动
        _unit = Units.Contains(section.Unit) ? section.Unit : Units[0];
        _mechanicalOriginOffset = section.MechanicalOriginOffset;
        _toleranceUpper = section.ToleranceUpper;
        _toleranceLower = section.ToleranceLower;

        Raise(nameof(Hardware));
        Raise(nameof(Unit));
        Raise(nameof(MechanicalOriginOffset));
        Raise(nameof(ToleranceUpper));
        Raise(nameof(ToleranceLower));
    }

    /// <inheritdoc />
    /// <remarks>只改写 <see cref="StationHardwareConfig.ModuleSectionJson"/>，
    /// 其余字段（含宿主将来新增的字段）原样保留。</remarks>
    public StationHardwareConfig WriteTo(StationHardwareConfig target)
    {
        ArgumentNullException.ThrowIfNull(target);

        target.ModuleSectionJson = JsonSerializer.Serialize(new VirtualPositionStationSection
        {
            Unit = Unit,
            MechanicalOriginOffset = MechanicalOriginOffset,
            ToleranceUpper = ToleranceUpper,
            ToleranceLower = ToleranceLower,
        });
        return target;
    }

    /// <inheritdoc />
    /// <remarks>UI 控件的上下限已挡掉越界；此处兜住程序化赋值/损坏配置。
    /// 公差下限大于上限属跨字段冲突，无法用 <c>ConfigRange</c> 表达，必须在此拦截。</remarks>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];

        if (ToleranceLower > ToleranceUpper)
        {
            errors.Add(string.Format(
                LanguageManager.Instance["HSW_ModulePanelLimitOrderError"],
                LanguageManager.Instance["HSW_VirtPos_ToleranceLower"],
                LanguageManager.Instance["HSW_VirtPos_ToleranceUpper"]));
        }

        return errors;
    }

    /// <summary>解析模块段：空串/缺失/损坏(json 非法) 一律回退出厂默认，不阻断设置页打开。</summary>
    private static VirtualPositionStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new VirtualPositionStationSection();
        }

        try
        {
            return JsonSerializer.Deserialize<VirtualPositionStationSection>(json)
                ?? new VirtualPositionStationSection();
        }
        catch (JsonException)
        {
            return new VirtualPositionStationSection();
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
