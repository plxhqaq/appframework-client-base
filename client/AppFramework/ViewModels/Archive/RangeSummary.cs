using AppFramework.Data.Processing.Models;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 范围串摘要：把 "[0,5];(1,2]" 拆成一段一段的规范文本，供输入框下方的 chips 预览。
    /// 解析口径与运行时工具完全一致（<see cref="RangeCollection.Parse"/>，无法识别的段自动跳过），
    /// 因此 chips 显示的段数可能少于用户手写的段数——差异由范围编辑器弹窗明示。
    /// </summary>
    public static class RangeSummary
    {
        /// <summary>取范围串的合法段列表（空串/全非法 → 空列表）</summary>
        public static IReadOnlyList<string> Of(string? rangeText)
        {
            IReadOnlyList<RangeSegment> segments = RangeCollection.Parse(rangeText).Segments;
            if (segments.Count == 0)
            {
                return [];
            }

            return segments.Select(RangeEditorViewModel.FormatSegment).ToList();
        }
    }
}
