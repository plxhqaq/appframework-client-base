namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 图表显示范围模式（批量导出设置项）。
    /// </summary>
    public enum CaseChartRangeMode
    {
        /// <summary>自动缩放：按曲线数据自适应轴范围（模块声明的范围只作无数据兜底）</summary>
        Auto = 0,

        /// <summary>固定：始终使用用户填写的矩形范围，超出部分被裁掉</summary>
        Fixed = 1,
    }

    /// <summary>
    /// 用户指定的图表显示范围（批量导出「固定图表显示范围」）。
    /// <para>
    /// 只支持<b>一个</b>矩形：一个 X 区间 + 一个 Y 区间（老程序图表配置里可能有多个矩形，
    /// 这里只取第一个的范围）。默认值由界面按模块声明的规格填入 —— 即老程序 <c>InitChart()</c>
    /// 的固定范围（<c>-5~180</c> / <c>-150~150</c>），不同模块各自跟随自己的老程序。
    /// </para>
    /// </summary>
    /// <param name="Mode">模式（自动缩放 / 固定）</param>
    /// <param name="XMin">X 轴下限</param>
    /// <param name="XMax">X 轴上限</param>
    /// <param name="YMin">Y 轴下限</param>
    /// <param name="YMax">Y 轴上限</param>
    public sealed record CaseChartRange(
        CaseChartRangeMode Mode,
        double XMin,
        double XMax,
        double YMin,
        double YMax)
    {
        /// <summary>自动缩放（不覆盖模块声明的范围）</summary>
        public static CaseChartRange Auto { get; } = new(CaseChartRangeMode.Auto, 0d, 0d, 0d, 0d);

        /// <summary>
        /// 范围是否可用：四个数都是有限值，且下限严格小于上限。
        /// <para>
        /// 下限等于上限时轴长为零，渲染后端会算出除以零的刻度步长（整张图空白或抛异常），
        /// 所以按「不可用」处理：批量导出在开始前拦下并提示，而不是逐条产出坏图。
        /// </para>
        /// </summary>
        public bool IsUsable =>
            double.IsFinite(XMin) && double.IsFinite(XMax) && double.IsFinite(YMin) && double.IsFinite(YMax)
            && XMin < XMax && YMin < YMax;

        /// <summary>
        /// 把范围套到模块声明的规格上。
        /// <para>
        /// 固定模式且范围可用时覆盖四个边界并关闭 <see cref="CaseChartSpec.AutoScaleRange"/> ——
        /// 两个后端都是「自动缩放为真才按数据重算」，关掉即按这里的固定值画；
        /// 自动模式（或范围不可用）原样返回，模块声明保持不变。
        /// </para>
        /// </summary>
        /// <param name="spec">模块声明的图表规格</param>
        /// <returns>应用范围后的规格</returns>
        public CaseChartSpec Apply(CaseChartSpec spec)
        {
            ArgumentNullException.ThrowIfNull(spec);
            if (Mode != CaseChartRangeMode.Fixed || !IsUsable)
            {
                return spec;
            }

            return spec with
            {
                XMin = XMin,
                XMax = XMax,
                YMin = YMin,
                YMax = YMax,
                AutoScaleRange = false,
            };
        }
    }
}
