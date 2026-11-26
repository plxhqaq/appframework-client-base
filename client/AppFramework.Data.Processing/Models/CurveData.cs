namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 曲线数据（不可变）。
    /// X/Y 为等长数组，全程使用 double[] 避免 List 拷贝带来的 GC 压力。
    /// 去程/回程曲线由采集阶段分别收集，键约定为 "Go"/"Back"/"Total"（滤波等工具可输出自定义键）。
    /// </summary>
    public sealed class CurveData
    {
        /// <summary>
        /// X 轴数据（如角度/位移）
        /// </summary>
        public double[] X { get; }

        /// <summary>
        /// Y 轴数据（如力/扭矩）
        /// </summary>
        public double[] Y { get; }

        /// <summary>
        /// 采集时间轴（ms，可选）。老程序存盘曲线（<c>时间,X,Y</c> 三列）的第 1 列，仅从带时间列的
        /// CSV 读入时才有值；引擎内部新算出的曲线为 null（写出时由调用方按名义步长回退）。
        /// <para>
        /// 为什么必须保留：老程序的采集时间不是等间隔（实测 206/210/214/216 …，间隔 2~4ms），
        /// 丢掉它就只能编造 1ms 步进，导出的「时间（ms）」列与老程序完全对不上。
        /// </para>
        /// </summary>
        public double[]? Time { get; }

        /// <summary>
        /// 数据点数量
        /// </summary>
        public int Count => X.Length;

        /// <summary>
        /// 创建曲线数据
        /// </summary>
        /// <param name="x">X 轴数组</param>
        /// <param name="y">Y 轴数组（须与 x 等长）</param>
        /// <param name="time">采集时间轴（可选，须与 x 等长；null = 无时间列）</param>
        /// <exception cref="ArgumentException">x/y 为 null 或长度不一致</exception>
        public CurveData(double[] x, double[] y, double[]? time = null)
        {
            if (x is null || y is null)
            {
                throw new ArgumentException("X/Y 数组不能为 null");
            }

            if (x.Length != y.Length)
            {
                throw new ArgumentException($"X/Y 数组长度不一致：X={x.Length}, Y={y.Length}");
            }

            if (time is not null && time.Length != x.Length)
            {
                throw new ArgumentException($"Time 与 X/Y 长度不一致：Time={time.Length}, X={x.Length}");
            }

            X = x;
            Y = y;
            Time = time;
        }

        /// <summary>
        /// 是否为空曲线（无数据点）
        /// </summary>
        public bool IsEmpty => X.Length == 0;
    }
}
