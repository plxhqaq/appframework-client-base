// ============================================================================
//  文件：CompositeThresholdSeparator.cs
//  说明：组合梯度阈值分离器（DI 单例）。Python 运行时可用时返回走 GMM 的分离器
//        （对齐老程序拐点结果）；PythonPath 未配置时返回 null（拐点检测走默认 Otsu）；
//        单次 GMM 调用失败时记一次 Warn 并回退老程序口径的 Otsu，保证不阻断测试。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Data.Processing.Tools.Python
{
    /// <summary>组合分离器：Python GMM 优先，不可用/失败回退原生 Otsu。</summary>
    public sealed class CompositeThresholdSeparator : IThresholdSeparator
    {
        private const string GmmScriptFileName = "gmm_helper.py";
        private const string GmmFunctionName = "separate_by_gmm";

        private readonly IPythonOperatorRunner _runner;
        private bool _fallbackWarned;

        /// <param name="runner">Python 算子执行器</param>
        public CompositeThresholdSeparator(IPythonOperatorRunner runner)
        {
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        }

        /// <inheritdoc />
        public Func<double[], double>? GetSeparator()
        {
            // Python 不可用（未配置路径）：不注入，拐点检测走默认 Otsu
            if (!_runner.IsAvailable)
            {
                return null;
            }

            return Separate;
        }

        /// <summary>GMM 分离；单次调用失败回退 Otsu（首次回退记一次 Warn）。</summary>
        private double Separate(double[] values)
        {
            PythonOperationResult<double> result = _runner.Execute<double>(
                GmmScriptFileName, GmmFunctionName, new { values });

            if (result.Success)
            {
                return result.Result;
            }

            if (!_fallbackWarned)
            {
                _fallbackWarned = true;
                AppLogger.Warn($"Python GMM 阈值分离失败，本会话内回退 Otsu：{result.Error}", "PythonOperator", category: LogCategory.Data);
            }

            // 回退也用老程序口径（byte 量化 + 高斯平滑），避免与 GMM 路径的量纲/量化习惯不一致
            return CurveMath.OtsuThresholdLegacy(values);
        }
    }
}
