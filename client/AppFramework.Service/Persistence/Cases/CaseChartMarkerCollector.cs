using AppFramework.Data.Processing.Models;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 从测试项结果里抽取图表标注点（拐点/峰谷等点类输出）。
    /// <para>
    /// 老程序的「界面显示」复选框只控制输出列表里该项是否显示，<b>不影响曲线上的标点</b>：
    /// 所以这里刻意不过滤 <see cref="TestItemResult.IsHidden"/>，也不看新架构的 MarkerVisible
    /// （那是「显示到图表」的独立开关）—— 导出老结构时必须与老程序效果一致。
    /// </para>
    /// <para>
    /// 但老程序<b>只给拐点 / 局部峰谷打点</b>（最大值/最小值/取值/统计类都不打）：
    /// 测试类型写在上游算法节点上，由引擎回溯到 <see cref="TestItemResult.MarkerSourceToolId"/>，
    /// 这里按 <see cref="LegacyMarkerToolIds"/> 过滤；为 null（无上游算法）也不打点。
    /// 值类项（无标注点）不产生标注；坐标非有限值（NaN/∞）跳过，避免渲染后端抛异常。
    /// </para>
    /// </summary>
    public static class CaseChartMarkerCollector
    {
        /// <summary>
        /// 老程序会打标点的测试类型（上游算法节点 ToolId）：拐点 + 局部峰谷。
        /// 其余（Max/Min/取值/分段统计/插值等）老程序曲线上一律不标注。
        /// </summary>
        private static readonly HashSet<string> LegacyMarkerToolIds = new(StringComparer.Ordinal)
        {
            "Curve.InflectionPoint",
            "Curve.LocalExtrema"
        };

        /// <summary>抽取标注点；<paramref name="items"/> 为 null 时返回空集合。</summary>
        public static IReadOnlyList<CaseChartMarker> Collect(IReadOnlyList<TestItemResult>? items)
        {
            if (items is null || items.Count == 0)
            {
                return [];
            }

            List<CaseChartMarker> markers = [];
            foreach (TestItemResult item in items)
            {
                if (item.Marker is not { } point || !double.IsFinite(point.X) || !double.IsFinite(point.Y))
                {
                    continue;
                }

                // 只标拐点/局部峰谷：老程序其它测试类型曲线上没有圆点
                if (item.MarkerSourceToolId is not { } source || !LegacyMarkerToolIds.Contains(source))
                {
                    continue;
                }

                markers.Add(new CaseChartMarker(
                    item.ItemName,
                    point.X,
                    point.Y,
                    item.MarkerColor,
                    item.MarkerLabelColor));
            }

            return markers;
        }
    }
}
