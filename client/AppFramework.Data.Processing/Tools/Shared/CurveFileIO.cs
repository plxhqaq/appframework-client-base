using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Correction;

namespace AppFramework.Data.Processing.Tools.Shared
{
    /// <summary>
    /// 曲线文件读写的宿主可见门面（薄封装）。
    /// 曲线校正 CSV 读取器 <see cref="CurveFileReader"/> 为 internal，仅供数据处理程序集内部使用；
    /// 宿主（节点编辑器标样曲线导入、工具预览曲线导入）需读同一格式 CSV 时统一经此门面，
    /// 避免在宿主复制解析逻辑，保证「解析口径单一入口」。
    /// </summary>
    public static class CurveFileIO
    {
        /// <summary>
        /// 读取曲线 CSV 文件（格式对齐 <see cref="CurveFileReader"/>：逗号/制表符分隔均可，2/3 列取 X/Y，表头与非法行跳过）。
        /// </summary>
        /// <param name="path">文件路径</param>
        /// <param name="curve">读取的曲线；失败时为 null</param>
        /// <param name="error">失败原因；成功时为 null</param>
        /// <returns>是否读取成功</returns>
        public static bool TryReadCurve(string path, out CurveData? curve, out string? error)
            => CurveFileReader.TryRead(path, out curve, out error);

        /// <summary>
        /// 解析点集串（"x,y;x,y"，行分隔分号/换行、列分隔逗号/空白）为 (X,Y) 数组。
        /// internal 的 <see cref="CorrectionMath"/> 宿主不可直调；编辑期预览与生成写回经此门面，
        /// 与运行时 Points 解析共用同一口径。
        /// </summary>
        public static bool TryParsePoints(string? text, out (double X, double Y)[]? points)
            => CorrectionMath.TryParsePoints(text, out points);
    }
}
