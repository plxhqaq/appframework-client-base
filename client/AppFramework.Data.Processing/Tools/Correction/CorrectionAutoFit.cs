using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Correction
{
    /// <summary>
    /// 数据校正自动拟合门面（数据链编辑器调用）：解析测量/目标数据并拟合最优校正参数，
    /// 编辑器将拟合结果固化为节点参数（resolvedMode/resolvedK/resolvedB 等）并记录校正日期；
    /// 运行时工具直接读取固化参数，不再在实际测试中重复拟合。
    /// </summary>
    public static class CorrectionAutoFit
    {
        /// <summary>固化校正方式键（Offset/Scale/Linear）</summary>
        public const string ModeKey = "resolvedMode";

        /// <summary>固化校正增益 K 键</summary>
        public const string KKey = "resolvedK";

        /// <summary>固化校正偏置 B 键</summary>
        public const string BKey = "resolvedB";

        /// <summary>固化 X 轴校正方式键</summary>
        public const string XModeKey = "resolvedXMode";

        /// <summary>固化 X 轴增益 K 键</summary>
        public const string XKKey = "resolvedXK";

        /// <summary>固化 X 轴偏置 B 键</summary>
        public const string XBKey = "resolvedXB";

        /// <summary>固化 Y 轴校正方式键</summary>
        public const string YModeKey = "resolvedYMode";

        /// <summary>固化 Y 轴增益 K 键</summary>
        public const string YKKey = "resolvedYK";

        /// <summary>固化 Y 轴偏置 B 键</summary>
        public const string YBKey = "resolvedYB";

        /// <summary>校正日期键（值格式见 <see cref="DateFormat"/>）</summary>
        public const string DateKey = "correctionDate";

        /// <summary>校正日期存储/显示格式</summary>
        public const string DateFormat = "yyyy-MM-dd HH:mm";

        /// <summary>
        /// 值校正拟合：解析测量值/目标值序列（目标单值自动广播），拟合最优校正方式与参数。
        /// </summary>
        public static bool TryFitValue(string? measurements, string? targets,
            out (string Mode, double K, double B) fit, out string? error)
        {
            fit = default;
            error = null;

            if (string.IsNullOrWhiteSpace(measurements) || string.IsNullOrWhiteSpace(targets))
            {
                error = "自动校正需要提供测量值与目标值";
                return false;
            }

            if (!CorrectionMath.TryParseValues(measurements, out double[]? measured)
                || !CorrectionMath.TryParseValues(targets, out double[]? target))
            {
                error = "数值解析失败：测量值与目标值须为数字";
                return false;
            }

            target = BroadcastSingleTarget(target, measured.Length);

            if (measured.Length != target.Length)
            {
                error = "测量值与目标值数量不一致";
                return false;
            }

            if (CorrectionMath.BestFit(measured, target) is not { } best)
            {
                error = "无法拟合校正参数";
                return false;
            }

            fit = (best.Mode, best.K, best.B);
            return true;
        }

        /// <summary>
        /// 点校正拟合：解析测量点/目标点序列（目标单点自动广播），X/Y 轴各自拟合最优校正参数。
        /// </summary>
        public static bool TryFitPoint(string? measurePoints, string? targetPoints,
            out (string XMode, double XK, double XB, string YMode, double YK, double YB) fit, out string? error)
        {
            fit = default;
            error = null;

            if (string.IsNullOrWhiteSpace(measurePoints) || string.IsNullOrWhiteSpace(targetPoints))
            {
                error = "自动校正需要提供测量点与目标点";
                return false;
            }

            if (!CorrectionMath.TryParsePoints(measurePoints, out (double X, double Y)[]? measured)
                || !CorrectionMath.TryParsePoints(targetPoints, out (double X, double Y)[]? target))
            {
                error = "点数据格式应为 x,y;x,y";
                return false;
            }

            target = BroadcastSingleTarget(target, measured.Length);

            if (measured.Length != target.Length)
            {
                error = "测量点与目标点数量不一致";
                return false;
            }

            double[] measuredX = new double[measured.Length];
            double[] targetX = new double[measured.Length];
            double[] measuredY = new double[measured.Length];
            double[] targetY = new double[measured.Length];
            for (int i = 0; i < measured.Length; i++)
            {
                measuredX[i] = measured[i].X;
                targetX[i] = target[i].X;
                measuredY[i] = measured[i].Y;
                targetY[i] = target[i].Y;
            }

            if (CorrectionMath.BestFit(measuredX, targetX) is not { } xBest
                || CorrectionMath.BestFit(measuredY, targetY) is not { } yBest)
            {
                error = "无法拟合校正参数";
                return false;
            }

            fit = (xBest.Mode, xBest.K, xBest.B, yBest.Mode, yBest.K, yBest.B);
            return true;
        }

        /// <summary>
        /// 曲线校正拟合：读取目标曲线与多条实测曲线 CSV（分号分隔路径），
        /// 逐条配对合并后拟合最优校正方式与参数。
        /// </summary>
        public static bool TryFitCurve(string? measureFiles, string? targetFile,
            out (string Mode, double K, double B) fit, out string? error)
        {
            fit = default;
            error = null;

            string[] measurePaths = (measureFiles ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (measurePaths.Length == 0 || string.IsNullOrWhiteSpace(targetFile))
            {
                error = "自动校正需要选择目标曲线文件与实测曲线文件";
                return false;
            }

            if (!CurveFileReader.TryRead(targetFile, out CurveData? target, out string? targetError))
            {
                error = $"目标曲线文件读取失败：{targetError}";
                return false;
            }

            List<CurveData> measures = new(measurePaths.Length);
            foreach (string path in measurePaths)
            {
                if (!CurveFileReader.TryRead(path, out CurveData? measure, out string? measureError))
                {
                    error = $"实测曲线文件读取失败：{measureError}";
                    return false;
                }

                measures.Add(measure!);
            }

            CorrectionMath.BuildCurvePairsMulti(measures, target!, out double[] measuredY, out double[] targetY);
            if (measuredY.Length < 2)
            {
                error = "曲线数据不足以拟合";
                return false;
            }

            if (CorrectionMath.BestFit(measuredY, targetY) is not { } best)
            {
                error = "无法拟合校正参数";
                return false;
            }

            fit = (best.Mode, best.K, best.B);
            return true;
        }

        /// <summary>
        /// 曲线 X 轴拟合：读取目标曲线与多条实测曲线 CSV（分号分隔路径），
        /// 按索引配对 X 后拟合最优 X 校正方式与参数。
        /// 与 Y 轴不同：X 轴本身正是待校正量，没有可在对方曲线上插值的独立自变量（Y 轴可以拿目标曲线的 X
        /// 去实测曲线上插值，X 轴没有这样的参考），所以只能要求实测与目标曲线点数一致后按索引配对；
        /// 点数不一致直接报错（不插值、不猜配对，宁可不校正也不给出错误的 K/B）。
        /// </summary>
        public static bool TryFitCurveX(string? measureFiles, string? targetFile,
            out (string Mode, double K, double B) fit, out string? error)
        {
            fit = default;
            error = null;

            string[] measurePaths = (measureFiles ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (measurePaths.Length == 0 || string.IsNullOrWhiteSpace(targetFile))
            {
                error = "X 轴自动校正需要选择目标曲线文件与实测曲线文件";
                return false;
            }

            if (!CurveFileReader.TryRead(targetFile, out CurveData? target, out string? targetError))
            {
                error = $"X 轴目标曲线文件读取失败：{targetError}";
                return false;
            }

            List<double> measuredX = [];
            List<double> targetX = [];
            foreach (string path in measurePaths)
            {
                if (!CurveFileReader.TryRead(path, out CurveData? measure, out string? measureError))
                {
                    error = $"X 轴实测曲线文件读取失败：{measureError}";
                    return false;
                }

                if (measure!.Count != target!.Count)
                {
                    error = $"X 轴自动校正要求实测曲线与目标曲线点数一致（实测 {measure.Count} 点，目标 {target.Count} 点）";
                    return false;
                }

                measuredX.AddRange(measure.X);
                targetX.AddRange(target.X);
            }

            if (measuredX.Count < 2)
            {
                error = "X 轴曲线数据不足以拟合";
                return false;
            }

            if (CorrectionMath.BestFit([.. measuredX], [.. targetX]) is not { } best)
            {
                error = "无法拟合 X 轴校正参数";
                return false;
            }

            fit = (best.Mode, best.K, best.B);
            return true;
        }

        /// <summary>
        /// 目标序列只有一个值而测量序列有多个时，把该值广播成等长序列。
        /// 不能直接对长度 1 的数组 Array.Fill：那只会在原地填一次，长度仍为 1，
        /// 随后的“数量一致”校验必然失败，单值广播形同虚设。
        /// </summary>
        private static T[] BroadcastSingleTarget<T>(T[] target, int measuredLength)
        {
            if (target.Length != 1 || measuredLength <= 1)
            {
                return target;
            }

            T[] broadcast = new T[measuredLength];
            Array.Fill(broadcast, target[0]);
            return broadcast;
        }
    }
}
