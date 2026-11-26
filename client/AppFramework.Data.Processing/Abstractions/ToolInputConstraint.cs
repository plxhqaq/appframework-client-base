using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Abstractions
{
    /// <summary>
    /// 工具输入约束（声明在工具代码中；编辑器连线校验与图校验器共用）。
    /// <see cref="AllowedKinds"/> 为 null 表示不限制输入类型；
    /// <see cref="MaxUpstreamCount"/> 为 0 表示不限制上游数量，大于 0 为最大上游数。
    /// </summary>
    /// <param name="AllowedKinds">允许的上游输出数据类型集合（null = 不限）</param>
    /// <param name="MaxUpstreamCount">最大上游节点数（0 = 不限）</param>
    /// <param name="RequiredKinds">必需命中的上游输出数据类型集合（null = 无必需类型；每类至少命中一个上游）</param>
    public sealed record ToolInputConstraint(IReadOnlyCollection<DataKind>? AllowedKinds, int MaxUpstreamCount,
        IReadOnlyCollection<DataKind>? RequiredKinds = null)
    {
        /// <summary>
        /// 无任何输入约束（如数学表达式工具）
        /// </summary>
        public static ToolInputConstraint Unrestricted { get; } = new(null, 0);

        /// <summary>
        /// 单上游且输出类型限定（如输入适配器/算法工具仅接受一条曲线）
        /// </summary>
        public static ToolInputConstraint Single(DataKind kind) => new([kind], 1);

        /// <summary>
        /// 组合输入：上游总数为必需类型数，且每类必需类型至少命中一个（如 1 点 + 1 曲线）
        /// </summary>
        public static ToolInputConstraint Combination(params DataKind[] requiredKinds)
            => new(requiredKinds, requiredKinds.Length, requiredKinds);
    }
}
