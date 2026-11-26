using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Rendering.Charts
{
    /// <summary>
    /// 一条待绘制曲线（已把模块的声明式规格与真实数据绑好）。
    /// </summary>
    /// <param name="Curve">曲线样式声明</param>
    /// <param name="Data">曲线数据；null 表示数据源缺失（该曲线跳过）</param>
    public sealed record CaseChartCurveData(CaseChartCurve Curve, CurveData? Data);

    /// <summary>
    /// 图表渲染后端（老结构 = ZedGraph，新结构 = ScottPlot）。
    /// <para>接口只收「样式声明 + X/Y 数组」，不出现任何渲染库类型，便于替换后端与单测。</para>
    /// </summary>
    public interface ICaseChartRenderer
    {
        /// <summary>渲染为 PNG 字节</summary>
        /// <param name="spec">图表规格</param>
        /// <param name="curves">曲线（顺序 = 图例顺序）</param>
        /// <param name="token">取消令牌</param>
        byte[] Render(CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves, CancellationToken token);
    }

    /// <summary>
    /// 把「规格声明 + 数据链输入」组装成待绘制曲线序列。
    /// <para>
    /// <see cref="CaseChartCurve.MarkerSeriesKey"/> 令牌不出现在返回值里：标注点属于运行结果
    /// （由 <see cref="ICaseChartRenderer"/> 从 <see cref="CaseChartSpec.Markers"/> 画），
    /// 这里只跳过它，不为它构造任何静态数据点。
    /// </para>
    /// </summary>
    public static class CaseChartDataResolver
    {
        /// <summary>组装曲线序列；缺失数据源的曲线会被跳过并追加一条 warning</summary>
        /// <param name="spec">图表规格</param>
        /// <param name="inputs">数据链输入</param>
        /// <param name="warnings">warning 收集器（已本地化文案）</param>
        public static IReadOnlyList<CaseChartCurveData> Resolve(
            CaseChartSpec spec,
            IReadOnlyDictionary<string, CurveData> inputs,
            IList<string>? warnings)
        {
            ArgumentNullException.ThrowIfNull(spec);
            ArgumentNullException.ThrowIfNull(inputs);

            List<CaseChartCurveData> resolved = [];
            foreach (CaseChartCurve curve in spec.Curves ?? [])
            {
                // 标注点系列：数据不在数据链里（运行时注入），也不是「缺失数据源」，直接跳过
                if (string.Equals(curve.SourceKey, CaseChartCurve.MarkerSeriesKey, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!inputs.TryGetValue(curve.SourceKey, out CurveData? data) || data is null)
                {
                    data = null;
                }

                if (data is null || data.IsEmpty)
                {
                    // 键不存在：模块可以声明一条只有某种结构才有的曲线，不视为错误
                    warnings?.Add(string.Format(
                        CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_BatchWarnChartCurveMissingFormat"],
                        curve.Title,
                        curve.SourceKey));
                    continue;
                }

                resolved.Add(new CaseChartCurveData(curve, data));
            }

            return resolved;
        }
    }
}
