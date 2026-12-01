namespace AppFramework.Module.RightWiperMotor.Models;

/// <summary>显示顺序解析：档案顺序在前，缺失/非法键按默认顺序补足。</summary>
internal static class RightWiperNumericOrder
{
    public static IReadOnlyList<string> Resolve(
        IReadOnlyList<string>? stored,
        IReadOnlyList<string> defaults)
    {
        List<string> order = [];
        foreach (string key in stored ?? [])
        {
            if (defaults.Contains(key) && !order.Contains(key))
            {
                order.Add(key);
            }
        }

        foreach (string key in defaults)
        {
            if (!order.Contains(key))
            {
                order.Add(key);
            }
        }

        return order;
    }
}
