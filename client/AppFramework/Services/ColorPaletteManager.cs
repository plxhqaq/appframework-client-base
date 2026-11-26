using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.ViewModels.Archive;

namespace AppFramework.Services;

/// <summary>
/// 统一命名色板管理：数据链各处「颜色下拉」共用的预设色集合，来自 <see cref="ColorPaletteSettings"/>（ColorPalette.json）。
/// 首次读取时若配置为空则以内置默认色板（含纯色系）初始化并回写；色板编辑窗保存后 <see cref="Version"/> 递增，
/// 让各宿主 VM 的下拉选项按需重建（无需事件订阅，避免泄漏）。
/// </summary>
public static class ColorPaletteManager
{
    private static readonly object Sync = new();
    private static List<ColorEntry> _cache = [];
    private static int _version;

    /// <summary>色板版本号：每次 <see cref="Save"/>/<see cref="Reload"/> 递增，宿主 VM 据此判断缓存是否失效。</summary>
    public static int Version
    {
        get
        {
            lock (Sync)
            {
                return _version;
            }
        }
    }

    /// <summary>当前命名色板（只读快照，按显示顺序）。</summary>
    public static IReadOnlyList<ColorEntry> Palette
    {
        get
        {
            lock (Sync)
            {
                EnsureLoaded();
                return _cache;
            }
        }
    }

    /// <summary>
    /// 构建某颜色下拉的选项列表（特殊项文案 + 当前值 + 是否含「自定义...」）。
    /// 宿主 VM 每次重建自己的选项缓存时调用，取当下最新色板。
    /// </summary>
    public static IReadOnlyList<NamedColorOptionViewModel> BuildOptions(
        string? specialDisplay, string? currentValue, bool includeCustom = true)
    {
        lock (Sync)
        {
            EnsureLoaded();
            return NamedColorOptionViewModel.CreateList(specialDisplay, _cache, currentValue, includeCustom);
        }
    }

    /// <summary>
    /// 解析下拉选中值：普通项直接透传；命中「自定义...」哨兵则弹颜色选择器。
    /// </summary>
    /// <param name="selectedValue">ComboBox 写回的选中值（可能是色值、空串特殊项或自定义哨兵）。</param>
    /// <param name="currentValue">业务模型当前色值（作为选择器预选）。</param>
    /// <returns>要应用的新色值；返回 <c>null</c> 表示用户在自定义选择器里取消（调用方应保持原值并复位下拉）。</returns>
    public static string? ResolveSelection(string? selectedValue, string? currentValue)
    {
        // null = ComboBox 在 ItemsSource 绑定/重置瞬间清除选中值时的双向回写（并非用户点了某项）。
        // 按「取消/保持不变」处理，返回 null 让调用方复位到当前值：既避免清空→写回→重建选项→再清空
        // 的递归溢出，也避免把已有颜色误置为「空/自动」。
        if (selectedValue is null)
        {
            return null;
        }

        if (selectedValue != NamedColorOptionViewModel.CustomValue)
        {
            return selectedValue;
        }

        ColorPickResult? result = ColorPickerLauncher.Edit(currentValue);
        if (result is null)
        {
            return null;
        }

        // 旧实现：若勾选“保存到色板”则调 AddToPalette——造成与色板管理窗的双写冲突（预设列表不同步）；
        // 现在颜色选择器已缩为“仅选色”，此处直接回写业务字段即可。
        return result.Hex;
    }

    /// <summary>把一组条目整体写回配置（色板编辑窗「确定」调用）；空集回退默认色板。</summary>
    public static void Save(IReadOnlyList<ColorEntry> entries)
    {
        List<ColorEntry> normalized = [];
        foreach (ColorEntry entry in entries)
        {
            string hex = ColorEntry.Normalize(entry.HexValue);
            if (hex.Length == 0)
            {
                continue;
            }

            // 同名色值去重（避免用户误加重复项）
            if (normalized.Exists(e => e.HexValue == hex))
            {
                continue;
            }

            normalized.Add(new ColorEntry { Name = entry.Name?.Trim() ?? string.Empty, HexValue = hex });
        }

        if (normalized.Count == 0)
        {
            normalized = ColorPaletteSettings.GetDefaultColors();
        }

        WriteToConfig(normalized);
        lock (Sync)
        {
            _cache = normalized;
            _version++;
        }
    }

    /// <summary>恢复为内置默认色板。</summary>
    public static void ResetToDefault()
    {
        List<ColorEntry> defaults = ColorPaletteSettings.GetDefaultColors();
        WriteToConfig(defaults);
        lock (Sync)
        {
            _cache = defaults;
            _version++;
        }
    }

    private static void WriteToConfig(List<ColorEntry> entries)
    {
        ColorPaletteSettings settings = new() { Colors = entries };
        ConfigManager.Instance.Set(settings);
    }

    /// <summary>
    /// 从配置载入色板到内存缓存；文件缺失/为空则用默认色板初始化并回写。
    /// 调用方须已持有 <see cref="Sync"/> 锁。
    /// </summary>
    private static void EnsureLoaded()
    {
        if (_cache.Count > 0)
        {
            return;
        }

        ColorPaletteSettings settings = ConfigManager.Instance.Get<ColorPaletteSettings>();
        if (settings.Colors is null || settings.Colors.Count == 0)
        {
            settings.Colors = ColorPaletteSettings.GetDefaultColors();
            ConfigManager.Instance.Set(settings);
        }

        _cache = [.. settings.Colors];
    }

    /// <summary>从配置重新载入（外部改过 ColorPalette.json 时调用）。</summary>
    public static void Reload()
    {
        lock (Sync)
        {
            _cache = [];
            EnsureLoaded();
            _version++;
        }
    }
}
