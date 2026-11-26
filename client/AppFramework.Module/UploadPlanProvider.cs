using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Upload;

namespace AppFramework.Module
{
    /// <summary>
    /// 上传编排解析器（单例）：按 <see cref="TestResultPersistenceContext.ModuleId"/> 找到模块的
    /// <see cref="IModuleUploadContribution"/> 并产出 <see cref="UploadPlan"/>。
    ///
    /// 异常隔离：模块的 <see cref="IModuleUploadContribution.BuildPlan"/> 抛异常只记 Warn 并返回 null
    /// （回退全量上传），绝不把模块缺陷扩散到落库后的上传旁路。
    /// </summary>
    public sealed class UploadPlanProvider
    {
        private readonly ITestModuleRegistry _registry;

        public UploadPlanProvider(ITestModuleRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        /// <summary>
        /// 产出本此测试的上传编排；无贡献/异常/空编排时返回 null（= 调用方按全量装配）。
        /// </summary>
        /// <param name="context">持久化上下文（落库成功后传入）</param>
        /// <param name="result">本次数据链执行结果</param>
        public UploadPlan? Build(TestResultPersistenceContext context, GraphExecutionResult result)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(result);

            IModuleUploadContribution? contribution = _registry.Get(context.ModuleId)?.UploadContribution;
            if (contribution is null)
            {
                return null;
            }

            try
            {
                UploadPlan? plan = contribution.BuildPlan(new UploadPlanInput(
                    context.ModuleId,
                    context.StationNumber,
                    context.StationName ?? string.Empty,
                    context.SerialNumber,
                    context.ArchiveName,
                    context.FinishedAt ?? DateTime.Now,
                    result));

                return plan is null || plan.Channels.Count == 0 ? null : plan;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"模块 {context.ModuleId} 上传编排失败，回退全量上传：{ex.Message}", "Upload", category: LogCategory.External);
                return null;
            }
        }
    }
}
