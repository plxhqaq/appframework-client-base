// ============================================================================
//  文件：ServoPressUnits.cs
//  说明：伺服压机压力单位换算（内部基准 kg；界面/导出/上传按显示单位）。
//        规则（审计确认）：
//          · kg  ：1 kg = 1 kg
//          · N   ：1 kg = 9.80665 N（固定，不使用 9.8）
//          · 自定义：1 kg = Factor × 自定义单位（Factor>0，名称为非空文本框）
//        步序/校正等压机寄存器为整数 kgf，因此写回压机前需四舍五入到整数 kg。
// ============================================================================

using System.Globalization;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Service.Persistence;

namespace AppFramework.Module.ServoPress.Models;

public enum ServoPressureUnitMode
{
    Kilogram = 0,
    Newton = 1,
    Custom = 2
}

/// <summary>压力显示单位换算器（不可变）。</summary>
public sealed record ServoPressUnitConverter(
    ServoPressureUnitMode Mode,
    string CustomName,
    double CustomFactor,
    int Decimals)
{
    public const double NewtonPerKilogram = 9.80665;

    public static ServoPressUnitConverter Default { get; } =
        new(ServoPressureUnitMode.Newton, string.Empty, 1.0, 1);

    /// <summary>1 kg 对应的显示单位数值（kg→display 乘数）。</summary>
    public double FactorFromKg => Mode switch
    {
        ServoPressureUnitMode.Kilogram => 1.0,
        ServoPressureUnitMode.Newton => NewtonPerKilogram,
        ServoPressureUnitMode.Custom => CustomFactor > 0 && double.IsFinite(CustomFactor) ? CustomFactor : 1.0,
        _ => 1.0
    };

    /// <summary>显示单位名称（kg / N / 自定义名称）。</summary>
    public string UnitName => Mode switch
    {
        ServoPressureUnitMode.Kilogram => "kg",
        ServoPressureUnitMode.Newton => "N",
        ServoPressureUnitMode.Custom => string.IsNullOrWhiteSpace(CustomName) ? "自定义" : CustomName.Trim(),
        _ => "kg"
    };

    /// <summary>kg → 显示单位。</summary>
    public double FromKg(double kilograms) => kilograms * FactorFromKg;

    /// <summary>显示单位 → kg。</summary>
    public double ToKg(double displayValue) => displayValue / FactorFromKg;

    /// <summary>kg → 压机整型 kgf（四舍五入，越界裁剪）。</summary>
    public static int ToPressIntegerKg(double kilograms)
    {
        double rounded = Math.Round(kilograms, MidpointRounding.AwayFromZero);
        if (rounded >= int.MaxValue) return int.MaxValue;
        if (rounded <= int.MinValue) return int.MinValue;
        return (int)rounded;
    }

    /// <summary>按配置小数位格式化显示单位数值。</summary>
    public string FormatFromKg(double kilograms)
    {
        double display = FromKg(kilograms);
        int decimals = Math.Clamp(Decimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);
        return display.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <summary>格式化压机整数 kg（用于步序/校正回显，整数值也按显示单位换算）。</summary>
    public string FormatPressKg(int kilograms) => FormatFromKg(kilograms);

    /// <summary>把用户输入的显示单位值转换为压机整型 kg；非法输入返回 false。</summary>
    public bool TryParsePressKg(string? displayText, out int kilograms)
    {
        kilograms = 0;
        if (string.IsNullOrWhiteSpace(displayText)
            || !double.TryParse(displayText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double display)
            || !double.IsFinite(display))
        {
            return false;
        }

        kilograms = ToPressIntegerKg(ToKg(display));
        return true;
    }

    /// <summary>从设置值构造；自定义名称空/系数非法时回退 1/名称默认。</summary>
    public static ServoPressUnitConverter Create(
        ServoPressureUnitMode mode, string? customName, double customFactor, int decimals)
    {
        double factor = customFactor > 0 && double.IsFinite(customFactor) ? customFactor : 1.0;
        return new ServoPressUnitConverter(mode, customName ?? string.Empty, factor, Math.Clamp(decimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces));
    }
}

/// <summary>
/// 压力显示单位运行时上下文：供档案步序编辑器等无法直接拿到设置面板实例的界面读取当前显示单位。
/// 站点上下文加载设置/面板修改单位/主页刷新时更新；默认 N（内部基准 kg）。
/// </summary>
public static class ServoPressUnitContext
{
    private static ServoPressUnitConverter _current = ServoPressUnitConverter.Default;

    public static ServoPressUnitConverter Current => Volatile.Read(ref _current);

    public static event EventHandler? Changed;

    public static void Update(ServoPressStationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        Update(section.UnitConverter);
    }

    public static void Update(ServoPressUnitConverter converter)
    {
        _current = converter;
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
