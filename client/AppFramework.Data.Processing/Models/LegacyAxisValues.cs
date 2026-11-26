namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 老结构产物（汇总 CSV / 数据图片合成 xlsx / 工位面板表格）的两轴取值口径。
    /// <para>
    /// 老程序把测试项的两轴分别叫「荷重」与「角度」：点类项（拐点/峰谷/查值类）取标注点的
    /// Y / X；纯值项（统计/表达式计算）两列同填该判定值。
    /// 新程序的 <see cref="TestItemResult.XValue"/>/<see cref="TestItemResult.YValue"/> 已按
    /// 「输出轴」筛选过（只输出 X 的点类项 YValue 为 null），不能直接当两轴用，
    /// 否则导出老结构时「实测」列会被写成角度值。
    /// </para>
    /// <para>三处产物必须共用本类，保证同一份数据在不同产物里取到同一对轴。</para>
    /// </summary>
    public static class LegacyAxisValues
    {
        /// <summary>「荷重/实测」轴：点类项取标注点 Y，纯值项取判定值。</summary>
        public static double? Load(TestItemResult item) => item.Marker?.Y ?? item.Value;

        /// <summary>「角度」轴：点类项取标注点 X，纯值项回填同一判定值（老程序计算项也这样回填）。</summary>
        public static double? Angle(TestItemResult item) => item.Marker?.X ?? item.Value;
    }
}
