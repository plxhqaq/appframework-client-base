namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 曲线上的坐标点（不可变）。
    /// 对标老程序 PointModel：找拐点、曲线上找指定点、区间找符合条件的点等
    /// 算法工具的输出载体，传递给后处理输出节点做 X/Y 判定与曲线标注。
    /// </summary>
    public readonly record struct CurvePoint(double X, double Y, double Time = 0);
}
