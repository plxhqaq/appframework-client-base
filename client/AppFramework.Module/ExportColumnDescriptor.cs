namespace AppFramework.Module
{
    /// <summary>
    /// 模块自定义导出列描述符。
    /// ValueExtractor 参数：(HistoryRecord, PersistencePayload?) → string。
    /// 使用 object 避免模块抽象层对持久化层的直接引用，框架层调用时传入实际类型并做转换。
    /// </summary>
    public sealed record ExportColumnDescriptor(
        string HeaderKey,
        Func<object, object?, string> ValueExtractor
    );
}
