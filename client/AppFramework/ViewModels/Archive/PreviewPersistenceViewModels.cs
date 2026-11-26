using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 测试预览页导出抽屉里的数据持久化节点分组（组头 = 节点名，组内 = 该节点收集到的上游条目）。
    /// 只读：预览页不改持久化配置，导出请求仍由引擎产出的 <see cref="PersistenceRequest"/> 组装。
    /// </summary>
    public sealed class PreviewPersistenceGroupViewModel
    {
        /// <summary>
        /// 建立一个持久化分组。
        /// </summary>
        /// <param name="nodeName">数据持久化节点显示名</param>
        /// <param name="entries">该节点收集到的条目</param>
        public PreviewPersistenceGroupViewModel(string nodeName, IReadOnlyList<PreviewPersistenceEntryViewModel> entries)
        {
            NodeName = string.IsNullOrWhiteSpace(nodeName) ? "-" : nodeName;
            Entries = entries ?? [];
        }

        /// <summary>数据持久化节点显示名</summary>
        public string NodeName { get; }

        /// <summary>落盘条目</summary>
        public IReadOnlyList<PreviewPersistenceEntryViewModel> Entries { get; }

        /// <summary>条目数（组头右侧的计数）</summary>
        public string EntryCountText => string.Format(CultureInfo.CurrentCulture,
            LanguageManager.Instance["PRV_ExportGroupFormat"], Entries.Count.ToString(CultureInfo.CurrentCulture));
    }

    /// <summary>
    /// 导出抽屉里的一行落盘条目：来源节点名 / 数据类型 / 规模 / 是否并入 xlsx。
    /// </summary>
    public sealed class PreviewPersistenceEntryViewModel
    {
        /// <summary>
        /// 包装一条持久化条目。
        /// </summary>
        /// <param name="entry">引擎产出的持久化条目</param>
        public PreviewPersistenceEntryViewModel(PersistenceEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            SourceName = string.IsNullOrWhiteSpace(entry.SourceName) ? "-" : entry.SourceName;
            KindText = EntryKindText(entry.Kind);
            SizeText = EntrySizeText(entry);
            ExportToXlsx = entry.ExportToXlsx;
        }

        /// <summary>来源节点名（同一上游携带多种载荷时引擎已加类型后缀消歧）</summary>
        public string SourceName { get; }

        /// <summary>数据类型显示名（曲线/点集/数值/字符串/测试项）</summary>
        public string KindText { get; }

        /// <summary>数据规模（曲线与点集取点数，其余显示值摘要）</summary>
        public string SizeText { get; }

        /// <summary>是否并入「数据图片合成」xlsx（仅曲线类条目的标记有意义）</summary>
        public bool ExportToXlsx { get; }

        /// <summary>数据类型显示名（术语与工具参数面板保持一致）</summary>
        private static string EntryKindText(DataKind kind) => kind switch
        {
            DataKind.Curve => LanguageManager.Instance["ARC_KindCurve"],
            DataKind.Points => LanguageManager.Instance["ARC_KindPoints"],
            DataKind.Value => LanguageManager.Instance["ARC_KindValue"],
            DataKind.String => LanguageManager.Instance["ARC_KindString"],
            DataKind.TestItem => LanguageManager.Instance["ARC_KindTestItem"],
            _ => kind.ToString(),
        };

        /// <summary>数据规模文本（曲线/点集取点数；数值取三位小数；字符串直接原文）</summary>
        private static string EntrySizeText(PersistenceEntry entry) => entry.Kind switch
        {
            DataKind.Curve => string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_ExportEntrySizeCurveFormat"],
                (entry.Curve?.Count ?? 0).ToString(CultureInfo.CurrentCulture)),
            DataKind.Points => string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_ExportEntrySizePointsFormat"],
                (entry.Points?.Count ?? 0).ToString(CultureInfo.CurrentCulture)),
            DataKind.Value => entry.Value.HasValue
                ? entry.Value.Value.ToString("F3", CultureInfo.InvariantCulture)
                : PreviewTestItemState.EmptyText,
            DataKind.String => string.IsNullOrEmpty(entry.StringValue) ? PreviewTestItemState.EmptyText : entry.StringValue!,
            DataKind.TestItem => entry.TestItem is { } item
                ? $"{PreviewTestItemState.StateText(item)} · {PreviewTestItemState.ValueText(item)}"
                : PreviewTestItemState.EmptyText,
            _ => PreviewTestItemState.EmptyText,
        };
    }
}
