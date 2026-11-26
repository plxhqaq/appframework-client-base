namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 声明模块需要持久化的内容类别。
    /// 框架据此决定是否调用对应的写入器。
    /// </summary>
    [Flags]
    public enum PersistenceContentKind
    {
        None = 0,
        CurveData = 1,
        PointData = 2,
        ValueData = 4,
        TestItemDetail = 8,
        ChartScreenshot = 16,
        PanelScreenshot = 32,
        CompositeExcel = 64,
        Summary = 128,
        All = CurveData | PointData | ValueData | TestItemDetail
            | ChartScreenshot | PanelScreenshot | CompositeExcel | Summary
    }
}
