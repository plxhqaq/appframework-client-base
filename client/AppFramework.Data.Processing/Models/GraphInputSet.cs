namespace AppFramework.Data.Processing.Models;

/// <summary>
/// 数据链执行输入集合：曲线输入（X/Y/Time）与标量稳态值输入（如伺服压机最大压力/最后压力）。
/// 键与数据源节点 <see cref="GraphNode.InputKey"/> 对应；旧模块只传曲线时兼容。
/// </summary>
public sealed record GraphInputSet(
    IReadOnlyDictionary<string, CurveData> Curves,
    IReadOnlyDictionary<string, double> Values)
{
    public static IReadOnlyDictionary<string, double> EmptyValues { get; } = new Dictionary<string, double>();

    public static GraphInputSet FromCurves(IReadOnlyDictionary<string, CurveData> curves) =>
        new(curves, EmptyValues);

    public bool IsEmpty =>
        (Curves.Count == 0 || Curves.Values.All(c => c.IsEmpty))
        && Values.Count == 0;
}
