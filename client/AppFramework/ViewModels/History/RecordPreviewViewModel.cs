using AppFramework.Data.Processing.Models;

namespace AppFramework.ViewModels.History
{
    /// <summary>
    /// 记录预览页签类型（决定预览面板内容模板）
    /// </summary>
    public enum PreviewTabKind
    {
        /// <summary>总览（曲线聚合 + 测试项列表）</summary>
        Overview = 0,

        /// <summary>曲线数据（逐点文本）</summary>
        Curve = 1,

        /// <summary>点数据（逐点文本）</summary>
        Points = 2,

        /// <summary>数值数据（数值/字符串条目文本）</summary>
        Values = 3,

        /// <summary>测试项（测试项全集文本）</summary>
        Items = 4,

        /// <summary>图像存档（图表/工位截图）</summary>
        Images = 5,
    }

    /// <summary>
    /// 预览页签（标题 + 内容载荷；内容由 <see cref="Kind"/> 决定）
    /// </summary>
    public sealed class PreviewTabViewModel
    {
        /// <summary>页签标题（已本地化）</summary>
        public string Header { get; init; } = string.Empty;

        /// <summary>页签类型（模板选择依据）</summary>
        public PreviewTabKind Kind { get; init; }

        /// <summary>曲线条目（总览页签图表渲染）</summary>
        public IReadOnlyList<PersistenceEntry> Entries { get; init; } = [];

        /// <summary>测试项全集（总览页签列表）</summary>
        public IReadOnlyList<TestItemResult> Items { get; init; } = [];

        /// <summary>数据页签文本（曲线/点/数值/测试项；内容在后台线程一次性构建）</summary>
        public string Text { get; init; } = string.Empty;

        /// <summary>图表截图（图像页签）</summary>
        public byte[]? ChartImage { get; init; }

        /// <summary>工位面板截图（图像页签）</summary>
        public byte[]? PanelImage { get; init; }
    }

    /// <summary>
    /// 记录预览（历史查询页右侧预览面板数据载体；每次打开记录整体重建）
    /// </summary>
    public sealed class RecordPreviewViewModel
    {
        /// <summary>预览标题（序列号 + 记录时间）</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>预览页签集合</summary>
        public IReadOnlyList<PreviewTabViewModel> Tabs { get; init; } = [];

        /// <summary>图表截图（记录级引用）</summary>
        public byte[]? ChartImage { get; init; }

        /// <summary>工位面板截图（记录级引用）</summary>
        public byte[]? PanelImage { get; init; }
    }
}
