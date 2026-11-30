namespace AppFramework.UI.Services;

public static class RangeEditorBridge
{
    public static Func<string?, string?>? Editor { get; set; }

    public static string? Edit(string? current) => Editor?.Invoke(current);
}
