using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ScottPlot;
using ScottPlot.WPF;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// ScottPlot 右键菜单的替代实现（<see cref="IPlotMenu"/>）。
    /// <para>为什么不用 ScottPlot 自带的默认菜单：它只接受纯文本标题，开关项只能在文字前拼 “✓ ”，
    /// 于是勾选项的文字比未勾选项右移一格，而菜单左侧本来就留着一列图标位，看上去像“勾选图标没画到该画的地方”。</para>
    /// <para>本实现把开关项做成真正的 <see cref="MenuItem.IsCheckable"/>：勾号由菜单模板画在左侧图标列，
    /// 文字与普通项左对齐；弹层皮肤（圆角 / 阴影 / 分区线 / 勾号颜色）全部沿用应用内的 Ant 菜单样式。</para>
    /// </summary>
    internal sealed class AntPlotMenu : IPlotMenu
    {
        private sealed class Entry
        {
            public required string Label { get; init; }

            public Action<ScottPlot.Plot>? Invoke { get; init; }

            public bool IsSeparator { get; init; }

            /// <summary>null = 普通项；true/false = 开关项及其当前勾选状态。</summary>
            public bool? IsChecked { get; init; }
        }

        private readonly WpfPlot _plotView;
        private readonly List<Entry> _entries = new();

        public AntPlotMenu(WpfPlot plotView) => _plotView = plotView;

        /// <summary>
        /// 菜单内的 <see cref="Separator"/> 会被 WPF 套上「左侧缩进到文字列」的自带样式，且优先级高于
        /// Application 级隐式样式（实测隐式样式在菜单里根本不生效），所以必须逐个显式挂上 Ant 分区线样式，
        /// 分区线才能顶到弹层左右边缘。
        /// </summary>
        private static Style? SeparatorStyle => Application.Current?.TryFindResource("AntMenuSeparatorStyle") as Style;

        public void Clear() => _entries.Clear();

        /// <summary>ScottPlot 的「恢复内置默认项」语义：应用里不提供内置项，等同清空。</summary>
        public void Reset() => _entries.Clear();

        public void Add(string label, Action<ScottPlot.Plot> action) =>
            _entries.Add(new Entry { Label = label, Invoke = action });

        /// <summary>开关项：勾选状态交给菜单样式画在左侧图标列，标题文字不再带任何前缀。</summary>
        public void AddToggle(string label, bool isChecked, Action<ScottPlot.Plot> action) =>
            _entries.Add(new Entry { Label = label, Invoke = action, IsChecked = isChecked });

        public void AddSeparator() =>
            _entries.Add(new Entry { Label = string.Empty, IsSeparator = true });

        public void ShowContextMenu(Pixel pixel)
        {
            // 没有可显示的项（例如宿主关掉了右键菜单）时直接不弹，避免出现空白弹层
            if (_entries.Count == 0)
            {
                return;
            }

            ContextMenu menu = new()
            {
                PlacementTarget = _plotView,
                Placement = PlacementMode.MousePoint,
            };

            foreach (Entry entry in _entries)
            {
                if (entry.IsSeparator)
                {
                    menu.Items.Add(new Separator { Style = SeparatorStyle });
                    continue;
                }

                MenuItem item = new() { Header = entry.Label };
                if (entry.IsChecked is { } isChecked)
                {
                    item.IsCheckable = true;
                    item.IsChecked = isChecked;
                }

                Action<ScottPlot.Plot>? invoke = entry.Invoke;
                item.Click += (_, _) => invoke?.Invoke(_plotView.Plot);
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        }
    }
}
