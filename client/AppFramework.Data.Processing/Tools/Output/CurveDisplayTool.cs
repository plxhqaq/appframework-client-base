using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Correction;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Data.Processing.Tools.Output
{
    /// <summary>
    /// 曲线输出工具（后处理输出分区，界面显示类处理节点）。
    /// 取唯一上游曲线输出，装配为一条曲线显示请求（图例名 + 显示颜色 + 是否显示到界面），
    /// 经引擎汇总到 <see cref="GraphExecutionResult.CurveDisplayRequests"/> 供工位图表消费；
    /// 曲线载荷原样透传给下游（可继续接测试项输出或数据持久化节点）。
    /// 本工具只负责“怎么显示”，不参与数据保存；曲线落盘/输出 xlsx 请用「曲线数据持久化」工具。
    /// 曲线名称（图例）取本节点（工具实例）名称，而非上游节点名。
    /// 输入：1 条上游曲线；输出：同一条曲线。
    /// 参数：curveColor(string=#E67E22，支持 #RRGGBB / #AARRGGBB)、showOnChart(bool=true)。
    /// 包络判定（可选，默认 judgeMode=Off 保持旧行为）：judgeMode(Off|Equation|Points)、
    /// upperExpression/lowerExpression(方程)、upperPoints/lowerPoints(点集 "x,y;x,y")、
    /// interpolation(Clamp|Linear|Step，默认 Clamp)、tolerance(容差，默认 0)。
    /// 启用时将 OK/NG 回填 <see cref="CurveDisplayRequest.JudgeEnabled"/>/IsOk/Error，
    /// 曲线仍原样透传供显示；引擎按节点 ParticipateInOverallJudge 决定是否计入总结果。
    /// </summary>
    public sealed class CurveDisplayTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Output.CurveDisplay";

        /// <inheritdoc />
        public string DisplayName => "曲线输出";

        /// <inheritdoc />
        public string Description => "取上游曲线用于界面图表显示（图例名取本节点名，曲线继续传递给下游）。参数：curveColor=曲线颜色(默认#E67E22)、showOnChart=显示到界面(默认true)；可选包络判定 judgeMode(Off|Equation|Points)/upperExpression/lowerExpression/upperPoints/lowerPoints/interpolation/tolerance";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Output;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Curve;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Single(DataKind.Curve);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            if (!MovingAverageFilterTool.TryGetCurve(context, out CurveData? curve, out ToolResult? fail))
            {
                return fail!;
            }

            // 图例名称取本节点（曲线输出工具实例）名称，而非上游节点名
            string sourceName = !string.IsNullOrWhiteSpace(context.NodeName)
                ? context.NodeName
                : DisplayName;

            string color = MovingAverageFilterTool.GetString(context, "curveColor", CurveMath.DefaultCurveColor);
            bool showOnChart = bool.TryParse(
                MovingAverageFilterTool.GetString(context, "showOnChart", "true"), out bool show) && show;
            bool showEnvelope = bool.TryParse(
                MovingAverageFilterTool.GetString(context, "showEnvelope", "false"), out bool showEnv) && showEnv;
            string envelopeColor = MovingAverageFilterTool.GetString(context, "envelopeColor", "#8E44AD");

            // 节点标识由引擎执行后回填（与持久化请求同一口径）
            CurveDisplayRequest request = new();
            CurveDisplayEntry entry = new()
            {
                SourceName = sourceName,
                Curve = curve,
                Color = CurveMath.NormalizeCurveColor(color),
                ShowOnChart = showOnChart,
            };
            request.Entries.Add(entry);

            // 包络判定（judgeMode=Off 时保持旧行为：仅显示，JudgeEnabled=false）
            EnvelopeSpec? spec = TryBuildEnvelopeSpec(context);
            if (spec is not null)
            {
                EnvelopeResult result = CurveMath.EvaluateEnvelope(curve!, spec);
                request.JudgeEnabled = true;
                request.IsOk = result.IsOk;
                request.Error = result.Error;

                // 包络显示：开关开启且有包络规格时，在当前曲线 X 上采样上下限折线，虚线叠加显示
                if (showEnvelope)
                {
                    double[] sampleXs = curve!.X;
                    CurveMath.SampleEnvelopePoints(spec, sampleXs,
                        out double[] ux, out double[] uy, out double[] lx, out double[] ly);
                    entry.Envelope = new EnvelopeDisplay
                    {
                        UpperX = ux,
                        UpperY = uy,
                        LowerX = lx,
                        LowerY = ly,
                        Color = CurveMath.NormalizeCurveColor(envelopeColor),
                    };
                }
            }

            // 曲线原样透传下游：显示与否不改变数据链载荷
            return ToolResult.Success(null, outputCurve: curve, curveDisplay: request);
        }

        /// <summary>
        /// 从参数装配包络规格；judgeMode=Off 或参数缺失/非法时返回 null（不判定）。
        /// </summary>
        private static EnvelopeSpec? TryBuildEnvelopeSpec(ToolExecutionContext context)
        {
            string modeText = MovingAverageFilterTool.GetString(context, "judgeMode", nameof(EnvelopeMode.Off));
            if (!Enum.TryParse<EnvelopeMode>(modeText, ignoreCase: true, out EnvelopeMode mode)
                || mode == EnvelopeMode.Off)
            {
                return null;
            }

            EnvelopeInterpolation interpolation =
                Enum.TryParse(MovingAverageFilterTool.GetString(context, "interpolation", nameof(EnvelopeInterpolation.Clamp)),
                    ignoreCase: true, out EnvelopeInterpolation parsed) ? parsed : EnvelopeInterpolation.Clamp;
            double tolerance = MovingAverageFilterTool.GetDouble(context, "tolerance", 0);

            if (mode == EnvelopeMode.Equation)
            {
                string upper = MovingAverageFilterTool.GetString(context, "upperExpression", string.Empty);
                string lower = MovingAverageFilterTool.GetString(context, "lowerExpression", string.Empty);
                if (string.IsNullOrWhiteSpace(upper) || string.IsNullOrWhiteSpace(lower))
                {
                    return null;
                }

                return new EnvelopeSpec
                {
                    Mode = EnvelopeMode.Equation,
                    UpperExpression = upper,
                    LowerExpression = lower,
                    Interpolation = interpolation,
                    Tolerance = tolerance,
                };
            }

            // Points / StandardCurve 模式：均解析上下限点集（"x,y;x,y"），任一为空则不判定。
            // StandardCurve 运行时语义等同 Points——仅读编辑期已生成并存盘的点集，绝不触碰标样文件。
            if (!CorrectionMath.TryParsePoints(
                    MovingAverageFilterTool.GetString(context, "upperPoints", string.Empty),
                    out (double X, double Y)[]? upperPoints)
                || !CorrectionMath.TryParsePoints(
                    MovingAverageFilterTool.GetString(context, "lowerPoints", string.Empty),
                    out (double X, double Y)[]? lowerPoints))
            {
                return null;
            }

            return new EnvelopeSpec
            {
                Mode = EnvelopeMode.Points,
                UpperPoints = upperPoints,
                LowerPoints = lowerPoints,
                Interpolation = interpolation,
                Tolerance = tolerance,
            };
        }
    }
}
