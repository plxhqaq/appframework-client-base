using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Module.Integration
{
    /// <summary>
    /// 测试前校验流水线（单例）：按注册顺序依次执行已启用的校验器，任一拒绝立即返回。
    /// <para>
    /// 失败策略为 <strong>fail-closed</strong>：校验器抛异常、超时、返回空结果，
    /// 一律视为「不允许测试」。宁可停机也不放行未校验的产品，这是产线准入的底线。
    /// </para>
    /// 流水线本身不认识任何具体系统；新增校验系统只需注册一个 <see cref="IPreTestValidator"/>。
    /// </summary>
    public sealed class PreTestValidationPipeline
    {
        /// <summary>单个校验器的默认超时（秒）：上游无响应时不至于把状态机挂太久</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        private const string LogSource = "Integration";

        private readonly IReadOnlyList<IPreTestValidator> _validators;
        private readonly TimeSpan _timeout;

        /// <param name="validators">已注册的校验器集合（DI 注入，顺序即执行顺序）</param>
        /// <param name="timeout">单个校验器超时；null = <see cref="DefaultTimeout"/></param>
        public PreTestValidationPipeline(IEnumerable<IPreTestValidator> validators, TimeSpan? timeout = null)
        {
            ArgumentNullException.ThrowIfNull(validators);

            _validators = [.. validators.Where(v => v is not null)];
            _timeout = timeout is { Ticks: > 0 } t ? t : DefaultTimeout;
        }

        /// <summary>已注册的校验器（诊断/界面展示用）</summary>
        public IReadOnlyList<IPreTestValidator> Validators => _validators;

        /// <summary>是否存在已启用的校验器（false 时可跳过整个校验阶段）</summary>
        public bool HasEnabledValidator => _validators.Any(v => v.IsEnabled);

        /// <summary>
        /// 依次执行已启用的校验器。全部通过才返回放行结论。
        /// 调用方主动取消时抛 <see cref="OperationCanceledException"/>（不是校验失败）。
        /// </summary>
        public async Task<PreTestValidationResult> ValidateAsync(
            PreTestValidationRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            foreach (IPreTestValidator validator in _validators)
            {
                if (!validator.IsEnabled)
                {
                    continue;
                }

                PreTestValidationResult? result;
                try
                {
                    result = await RunAsync(validator, request, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"测试前校验器 {validator.ValidatorId} 执行异常，按 fail-closed 拒绝：{ex.Message}", ex, LogSource, category: LogCategory.Test);
                    return PreTestValidationResult.Reject(
                        validator.ValidatorId,
                        "VALIDATOR_EXCEPTION",
                        $"{validator.ValidatorId} 校验异常：{ex.Message}");
                }

                if (result is null)
                {
                    AppLogger.Warn($"测试前校验器 {validator.ValidatorId} 未返回结论，按 fail-closed 拒绝", LogSource, category: LogCategory.Test);
                    return PreTestValidationResult.Reject(
                        validator.ValidatorId,
                        "VALIDATOR_NO_RESULT",
                        $"{validator.ValidatorId} 未返回校验结论");
                }

                if (!result.IsPermitted)
                {
                    AppLogger.Warn(
                        $"测试前校验被拒绝：Validator={result.ValidatorId}，SN={request.SerialNumber}，Code={result.Code}，Message={result.Message}",
                        LogSource, category: LogCategory.Test);
                    return result;
                }
            }

            return PreTestValidationResult.Permit();
        }

        /// <summary>执行单个校验器并施加超时；超时按拒绝表达（fail-closed）。</summary>
        private async Task<PreTestValidationResult> RunAsync(
            IPreTestValidator validator,
            PreTestValidationRequest request,
            CancellationToken cancellationToken)
        {
            using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(_timeout);

            try
            {
                return await validator.ValidateAsync(request, timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                AppLogger.Warn(
                    $"测试前校验器 {validator.ValidatorId} 超时（{_timeout.TotalSeconds:0} 秒），按 fail-closed 拒绝",
                    LogSource, category: LogCategory.Test);
                return PreTestValidationResult.Reject(
                    validator.ValidatorId,
                    "VALIDATOR_TIMEOUT",
                    $"{validator.ValidatorId} 校验超时（{_timeout.TotalSeconds:0} 秒）");
            }
        }
    }
}
