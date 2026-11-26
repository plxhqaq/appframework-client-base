using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Services;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Archive;

/// <summary>
/// 色板编辑窗的一行 = 一个命名色条目（<see cref="ColorEntry"/> 的可编辑包装）。
/// 任一字段变化都刷新色块画刷；「改色」按钮复用 <see cref="ColorPickerLauncher"/> 取色。
/// </summary>
public sealed class ColorPaletteRowViewModel : ReactiveObject
{
    private string _name;
    private string _hexValue;

    public ColorPaletteRowViewModel(string name, string hexValue)
    {
        _name = name ?? string.Empty;
        _hexValue = hexValue ?? string.Empty;
        ChangeColorCommand = ReactiveCommand.Create(ChangeColor);
    }

    /// <summary>颜色显示名（可编辑）。</summary>
    public string Name
    {
        get => _name;
        set => this.RaiseAndSetIfChanged(ref _name, value ?? string.Empty);
    }

    /// <summary>颜色值（"#RRGGBB"，可编辑）。</summary>
    public string HexValue
    {
        get => _hexValue;
        set
        {
            string normalized = ColorEntry.Normalize(value);
            this.RaiseAndSetIfChanged(ref _hexValue, normalized);
            this.RaisePropertyChanged(nameof(ColorBrush));
        }
    }

    /// <summary>色块预览画刷（非法/空回退透明）。</summary>
    public System.Windows.Media.Brush ColorBrush => CreateBrush(_hexValue);

    /// <summary>「改色」：弹颜色选择器，确定后回写本色值。</summary>
    public ReactiveCommand<RxVoid, RxVoid> ChangeColorCommand { get; }

    private void ChangeColor()
    {
        ColorPickResult? result = ColorPickerLauncher.Edit(_hexValue);
        if (result is not null)
        {
            HexValue = result.Hex;
        }
    }

    /// <summary>导出为持久化条目。</summary>
    public ColorEntry ToEntry() => new() { Name = _name.Trim(), HexValue = _hexValue };

    private static System.Windows.Media.Brush CreateBrush(string color)
    {
        if (color.Length == 0)
        {
            return System.Windows.Media.Brushes.Transparent;
        }

        try
        {
            if (System.Windows.Media.ColorConverter.ConvertFromString(color) is System.Windows.Media.Color c)
            {
                System.Windows.Media.SolidColorBrush brush = new(c);
                brush.Freeze();
                return brush;
            }
        }
        catch (FormatException)
        {
            // 非法色值回退透明
        }

        return System.Windows.Media.Brushes.Transparent;
    }
}

/// <summary>
/// 色板编辑窗 VM：载入 <see cref="ColorPaletteManager"/> 的当前色板供增删改，
/// 确定后整体写回并让版本号递增（各处颜色下拉按需重建）。
/// </summary>
public sealed class ColorPaletteEditorViewModel : ViewModelBase
{
    /// <summary>可编辑色板行集合。</summary>
    public ObservableCollection<ColorPaletteRowViewModel> Rows { get; } = [];

    public ColorPaletteEditorViewModel()
    {
        foreach (ColorEntry entry in ColorPaletteManager.Palette)
        {
            Rows.Add(new ColorPaletteRowViewModel(entry.Name, entry.HexValue));
        }

        AddRowCommand = ReactiveCommand.Create(AddRow);
        RemoveRowCommand = ReactiveCommand.Create<ColorPaletteRowViewModel>(RemoveRow);
        ResetCommand = ReactiveCommand.Create(ResetToDefault);
    }

    /// <summary>新增一行（默认色黑、空名）。</summary>
    public ReactiveCommand<RxVoid, RxVoid> AddRowCommand { get; }

    /// <summary>删除指定行。</summary>
    public ReactiveCommand<ColorPaletteRowViewModel, RxVoid> RemoveRowCommand { get; }

    /// <summary>恢复内置默认色板。</summary>
    public ReactiveCommand<RxVoid, RxVoid> ResetCommand { get; }

    /// <summary>关窗动作（由窗体注入）。</summary>
    public Action<bool>? CloseAction { get; set; }

    private void AddRow()
    {
        Rows.Add(new ColorPaletteRowViewModel(string.Empty, "#000000"));
    }

    private void RemoveRow(ColorPaletteRowViewModel? row)
    {
        if (row is not null)
        {
            Rows.Remove(row);
        }
    }

    private void ResetToDefault()
    {
        Rows.Clear();
        foreach (ColorEntry entry in ColorPaletteSettings.GetDefaultColors())
        {
            Rows.Add(new ColorPaletteRowViewModel(entry.Name, entry.HexValue));
        }
    }

    /// <summary>确定：写回色板并递增版本（空集由 Manager 兜底回默认色板）。</summary>
    public void Confirm()
    {
        List<ColorEntry> entries = [];
        foreach (ColorPaletteRowViewModel row in Rows)
        {
            entries.Add(row.ToEntry());
        }

        ColorPaletteManager.Save(entries);
        CloseAction?.Invoke(true);
    }
}
