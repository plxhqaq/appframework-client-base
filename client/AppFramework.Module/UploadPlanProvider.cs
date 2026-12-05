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
        private readonly UploadRouter? _uploadRouter;

        public UploadPlanProvider(ITestModuleRegistry registry, UploadRouter? uploadRouter = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _uploadRouter = uploadRouter;
        }

        /// <summary>
        /// 产出本次测试的上传编排：先取模块贡献，再按模块集成绑定收窄通道
        /// （<see cref="UploadRouter"/>；未声明独占绑定的模块结果不变）。
        /// 无贡献/异常/空编排且无绑定约束时返回 null（= 调用方按全量装配）。
        /// </summary>
        /// <param name="context">持久化上下文（落库成功后传入）</param>
        /// <param name="result">本次数据链执行结果</param>
        public UploadPlan? Build(TestResultPersistenceContext context, GraphExecutionResult result)
            => ApplyRoute(BuildFromContribution(context, result), context.ModuleId);

        /// <summary>按集成绑定收窄模块贡献产出的编排；无独占绑定原样返回。</summary>
        private UploadPlan? ApplyRoute(UploadPlan? plan, string? moduleId)
        {
            UploadRouteConstraint? route = _uploadRouter?.Resolve(moduleId);
            if (route is null)
            {
                return plan;
            }

            IReadOnlyList<string> routeAllowed = route.AllowedChannelIds;
            if (plan is null)
            {
                return new UploadPlan([], routeAllowed);
            }

            IReadOnlyList<UploadChannelPlan> channels =
                [.. plan.Channels.Where(channel => channel is not null
                    && routeAllowed.Contains(channel.ChannelId, StringComparer.OrdinalIgnoreCase))];
            IReadOnlyList<string>? allowed = plan.AllowedChannelIds is null
                ? routeAllowed
                : [.. plan.AllowedChannelIds.Where(id => routeAllowed.Contains(id, StringComparer.OrdinalIgnoreCase))];

            return plan with { Channels = channels, AllowedChannelIds = allowed };
        }

        private UploadPlan? BuildFromContribution(TestResultPersistenceContext context, GraphExecutionResult result)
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

                IReadOnlyList<string>? allowedChannels = plan?.AllowedChannelIds ?? contribution.AllowedChannelIds;
                IReadOnlyList<string>? excludedChannels = plan?.ExcludedChannelIds ?? contribution.ExcludedChannelIds;
                if (plan is null || (plan.Channels.Count == 0 && plan.ExcludedChannelIds.Count == 0))
                {
                    return allowedChannels is null && excludedChannels is not { Count: > 0 }
                        ? null
                        : new UploadPlan([], allowedChannels) { ExcludedChannelIds = excludedChannels ?? [] };
                }
                if (plan.AllowedChannelIds is null && contribution.AllowedChannelIds is null
                    && contribution.ExcludedChannelIds.Count == 0)
                    return plan;
                return plan with
                {
                    AllowedChannelIds = plan.AllowedChannelIds ?? contribution.AllowedChannelIds,
                    ExcludedChannelIds = plan.ExcludedChannelIds.Count > 0
                        ? plan.ExcludedChannelIds
                        : contribution.ExcludedChannelIds
                };
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"模块 {context.ModuleId} 上传编排失败，保留模块固定通道约束：{ex.Message}", "Upload", category: LogCategory.External);
                return contribution.AllowedChannelIds is { } allowedChannels
                    || contribution.ExcludedChannelIds.Count > 0
                    ? new UploadPlan([], contribution.AllowedChannelIds)
                    {
                        ExcludedChannelIds = contribution.ExcludedChannelIds
                    }
                    : null;
            }
        }
    }
}
