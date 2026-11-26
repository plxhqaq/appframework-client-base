namespace AppFramework.Module.Integration
{
    /// <summary>
    /// 测试前校验器（<see cref="IntegrationApiCategory.Validation"/> 类接口的运行时契约）。
    /// <para>
    /// 约定：实现内部<strong>不得抛异常</strong>，网络不可达、超时、上游拒绝等一律用
    /// <see cref="PreTestValidationResult"/> 表达；<see cref="PreTestValidationPipeline"/> 仍会
    /// 兜底捕获一次并按 fail-closed 处理。
    /// </para>
    /// 新增一类校验（工装码、工单绑定等）= 新增一个实现并注册到 DI，模块侧零改动。
    /// </summary>
    public interface IPreTestValidator
    {
        /// <summary>校验器唯一标识（出现在日志与界面提示里）</summary>
        string ValidatorId { get; }

        /// <summary>当前配置下是否参与校验（关闭时流水线直接跳过本校验器）</summary>
        bool IsEnabled { get; }

        /// <summary>
        /// 执行校验。返回拒绝时流水线立即中止，不再询问后续校验器。
        /// </summary>
        Task<PreTestValidationResult> ValidateAsync(
            PreTestValidationRequest request,
            CancellationToken cancellationToken = default);
    }
}
