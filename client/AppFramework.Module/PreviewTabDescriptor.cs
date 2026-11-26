namespace AppFramework.Module
{
    /// <summary>
    /// 模块自定义预览页签描述符。
    /// Kind 使用字符串标识（PreviewTabKind 定义在 AppFramework 主项目中，模块抽象层不引用该程序集）。
    /// </summary>
    /// <param name="Kind">页签类型标识（对应 PreviewTabKind 的字符串形式，或模块自定义类型）</param>
    /// <param name="HeaderKey">本地化键</param>
    /// <param name="ViewModelType">自定义预览 VM 类型（null = 使用默认）</param>
    public sealed record PreviewTabDescriptor(
        string Kind,
        string HeaderKey,
        Type? ViewModelType
    );
}
