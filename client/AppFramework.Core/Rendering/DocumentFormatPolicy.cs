namespace AppFramework.Core.Rendering;

/// <summary>
/// 文档格式策略（ST-14）：哪些扩展名允许内嵌显示、哪个按 Markdown 语法解析。
/// <para>
/// 单独成类而不挂在 <see cref="MarkdownFlowRenderer"/> 上，是因为服务层
/// （<c>AppFramework.Service/Documents</c>）只需要一句“这个文件能不能内嵌”的判断，
/// 不该为它去依赖一个 WPF 渲染器；口径又必须只有一处，否则同步层的白名单与渲染器的白名单会各走各的。
/// </para>
/// </summary>
public static class DocumentFormatPolicy
{
    /// <summary>
    /// 可内嵌显示的扩展名：Markdown 族 + 纯文本族（.txt/.log/.json/.csv/.xml/.ini/.yml/.yaml）。
    /// PDF/HTML/图片等富格式不在其列——由调用方交系统默认程序打开。
    /// </summary>
    private static readonly HashSet<string> InlineViewableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".log", ".json", ".csv", ".xml", ".ini", ".yml", ".yaml",
    };

    /// <summary>扩展名是否可内嵌显示（Markdown 走语法解析，纯文本族等宽直出）。</summary>
    public static bool CanRender(string? fileName) =>
        InlineViewableExtensions.Contains(Path.GetExtension(fileName ?? string.Empty));

    /// <summary>是否按 Markdown 语法解析（仅 .md/.markdown）；其余可内嵌项按纯文本段落呈现。</summary>
    public static bool IsMarkdownSource(string? fileName)
    {
        string ext = Path.GetExtension(fileName ?? string.Empty);
        return ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    }
}
