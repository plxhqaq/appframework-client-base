// ============================================================================
//  文件：HipotPersistenceContribution.cs
//  说明：绝缘耐压模块持久化贡献声明（ITestModuleDescriptor 第五面）。
//        预览页签仅声明「测试项」：本模块无数据链条目（无曲线/无点数据），
//        图表与面板截图恒空——默认全量页签（总览含图表区/曲线/点/数值/图像）
//        只会渲染空图与空列表，按声明过滤后预览只剩测试项列表，
//        符合现场「预览不需要显示图表和多余内容」的要求。
//        保存/导出仍走框架默认（DeclaredContentKinds=全部）：CSV/XLSX 的测试项结果
//        随合成器产出的 2 项（直流耐压/绝缘电阻）按通用写入器落盘，导出写入器零改动。
// ============================================================================

using AppFramework.Data.Processing.Models;

namespace AppFramework.Module.HipotTest.UI
{
    /// <summary>
    /// 绝缘耐压模块持久化贡献：预览页签仅「测试项」，其余保持框架默认行为。
    /// </summary>
    internal sealed class HipotPersistenceContribution : IModulePersistenceContribution
    {
        /// <inheritdoc />
        public IReadOnlySet<PersistenceContentKind> DeclaredContentKinds { get; } =
            new HashSet<PersistenceContentKind> { PersistenceContentKind.All };

        /// <inheritdoc />
        public IReadOnlyList<IModuleFileContentProvider> FileContentProviders { get; } = [];

        /// <inheritdoc />
        public IReadOnlyList<ExportColumnDescriptor> ExtraExportColumns { get; } = [];

        /// <inheritdoc />
        public IReadOnlyList<PreviewTabDescriptor> PreviewTabs { get; } =
            [new PreviewTabDescriptor("Items", "RQW_PreviewTab_Items", null)];
    }
}
