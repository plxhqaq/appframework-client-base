using System.Globalization;
using System.Windows;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
// 别名：WinForms 隐式 using 也引入 System.Drawing，画刷/颜色必须显式定向到 WPF 媒体类型
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 测试项结果的只读格式化口径：数值文本、OK/NG 文本、语义色、等级与判定范围摘要。
    /// 节点徽章（画布卡片扩展胶囊与悬浮卡）、图表标点、导出条目共用这一份，
    /// 避免同一项结果在三处各写一套格式与配色而慢慢跑偏。
    /// </summary>
    internal static class PreviewTestItemState
    {
        /// <summary>OK 绿（与工位图表标点同色）</summary>
        internal const string OkColor = "#2ECC71";

        /// <summary>NG 红（与工位图表标点同色）</summary>
        internal const string NgColor = "#E74C3C";

        /// <summary>无值占位（与工位页同口径）</summary>
        internal const string EmptyText = "-";

        /// <summary>判定结果文本（未判定 N/A；OK/NG 为常量，不随语言变）</summary>
        internal static string StateText(TestItemResult item) =>
            !item.IsJudged ? "N/A" : item.IsOk ? "OK" : "NG";

        /// <summary>判定结果文字前景色（OK 绿 / NG 红 / 未判定灰）</summary>
        internal static Brush StateBrush(TestItemResult item) => !item.IsJudged
            ? ThemeBrush("TextTertiaryBrush")
            : ParseBrush(item.IsOk ? OkColor : NgColor) ?? Brushes.Transparent;

        /// <summary>图表标点颜色（配置色优先，空则按判定 OK 绿/NG 红）</summary>
        internal static string MarkerColor(TestItemResult item) => string.IsNullOrWhiteSpace(item.MarkerColor)
            ? item.IsOk ? OkColor : NgColor
            : item.MarkerColor!;

        /// <summary>数值文本（点输出拼 X/Y 行；值输出为「标签: 值」；字符串输出原文）</summary>
        internal static string ValueText(TestItemResult item)
        {
            if (!string.IsNullOrEmpty(item.StringValue))
            {
                return item.StringValue!;
            }

            if (item.OutputAxis == OutputAxis.None)
            {
                return item.Value.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "{0}: {1:F3}",
                        item.ValueLabel ?? LanguageManager.Instance["STV_Value"], item.Value.Value)
                    : EmptyText;
            }

            List<string> parts = [];
            if (item.OutputAxis is OutputAxis.X or OutputAxis.XAndY)
            {
                parts.Add(item.XValue.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "{0}: {1:F3}", item.XLabel ?? "X", item.XValue.Value)
                    : EmptyText);
            }

            if (item.OutputAxis is OutputAxis.Y or OutputAxis.XAndY)
            {
                parts.Add(item.YValue.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "{0}: {1:F3}", item.YLabel ?? "Y", item.YValue.Value)
                    : EmptyText);
            }

            return string.Join(" / ", parts);
        }

        /// <summary>等级文本（未命中为 "-"）</summary>
        internal static string LevelText(TestItemResult item) =>
            string.IsNullOrEmpty(item.Level) ? EmptyText : item.Level!;

        /// <summary>等级背景色块（未配置透明）</summary>
        internal static Brush LevelBackgroundBrush(TestItemResult item) =>
            ParseBrush(item.LevelBackgroundColor) ?? Brushes.Transparent;

        /// <summary>等级文字色（未配置回退主题主文本色）</summary>
        internal static Brush LevelTextBrush(TestItemResult item) =>
            ParseBrush(item.LevelTextColor) ?? ThemeBrush("PrimaryTextBrush");

        /// <summary>
        /// 判定范围只读摘要（多段用「; 」连接；XAndY 组合判定附「· Y …」；空为 "-"）。
        /// </summary>
        /// <param name="xText">X（判定轴）范围原文</param>
        /// <param name="yText">Y 范围原文（非 XAndY 组合判定传 null）</param>
        internal static string JudgeRangeSummary(string? xText, string? yText)
        {
            IReadOnlyList<string> xSegments = RangeSummary.Of(xText);
            IReadOnlyList<string> ySegments = yText is null ? [] : RangeSummary.Of(yText);

            if (xSegments.Count == 0)
            {
                return ySegments.Count == 0
                    ? EmptyText
                    : $"Y {string.Join("; ", ySegments)}";
            }

            return ySegments.Count == 0
                ? string.Join("; ", xSegments)
                : $"{string.Join("; ", xSegments)} · Y {string.Join("; ", ySegments)}";
        }

        /// <summary>解析 "#RRGGBB"（含 #AARRGGBB）为冻结画刷；空/非法返回 null，由调用方决定回退色</summary>
        internal static Brush? ParseBrush(string? colorText)
        {
            if (string.IsNullOrWhiteSpace(colorText))
            {
                return null;
            }

            try
            {
                if (ColorConverter.ConvertFromString(colorText) is Color color)
                {
                    SolidColorBrush brush = new(color);
                    brush.Freeze();
                    return brush;
                }
            }
            catch (FormatException)
            {
                // 档案里的脏颜色串：交由调用方回退主题色，不影响结果读取
            }

            return null;
        }

        /// <summary>取主题画刷（资源缺失回退透明）</summary>
        internal static Brush ThemeBrush(string resourceKey)
        {
            if (Application.Current?.TryFindResource(resourceKey) is Brush brush)
            {
                return brush;
            }

            return Brushes.Transparent;
        }
    }
}
