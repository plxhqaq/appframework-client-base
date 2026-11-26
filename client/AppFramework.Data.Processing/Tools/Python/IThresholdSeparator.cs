// ============================================================================
//  文件：IThresholdSeparator.cs
//  说明：梯度阈值分离器抽象。返回一个"输入梯度数组 → 输出分离阈值"的委托，
//        供 CurveMath.FindInflectionPoint 作为可选参数注入；返回 null 表示
//        使用默认 Otsu。Python GMM 与原生 Otsu 回退由组合实现裁决。
// ============================================================================

namespace AppFramework.Data.Processing.Tools.Python
{
    /// <summary>梯度阈值分离器（为拐点检测提供可替换的大小端分离算法）。</summary>
    public interface IThresholdSeparator
    {
        /// <summary>
        /// 获取当前生效的分离器委托；返回 null 表示走默认 Otsu（不注入）。
        /// </summary>
        Func<double[], double>? GetSeparator();
    }
}
