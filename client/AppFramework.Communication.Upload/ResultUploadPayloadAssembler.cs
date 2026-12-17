using AppFramework.Communication.Upload.Models;
using AppFramework.Core.AppInfo;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Upload;

namespace AppFramework.Communication.Upload;

/// <summary>
/// 载荷组装器：从 TestResultPersistenceContext + GraphExecutionResult 组装 TestResultUploadPayload。
/// 在落库成功后由 StationViewModel 调用。
/// 需求2：可传入模块上传编排（<see cref="UploadPlan"/>），按通道预投影视图；
/// 未提供编排/编排为空时输出全量——行为与改造前逐字一致。
/// </summary>
public sealed class ResultUploadPayloadAssembler
{
    private readonly IUploadChannelCatalog? _catalog;

    /// <param name="catalog">通道目录（DI 注入）；为 null 时退回 <see cref="UploadChannelIds.IsKnown"/> 静态判定</param>
    public ResultUploadPayloadAssembler(IUploadChannelCatalog? catalog = null)
    {
        _catalog = catalog;
    }

    /// <summary>
    /// 从持久化上下文组装上传载荷。如果 ExecutionResult 为空或无数据则返回 null。
    /// </summary>
    /// <param name="context">持久化上下文</param>
    /// <param name="plan">模块上传编排（null = 全量）</param>
    public TestResultUploadPayload? Assemble(TestResultPersistenceContext context, UploadPlan? plan = null)
    {
        GraphExecutionResult? result = context.ExecutionResult;
        if (result is null || result.IsEmptyCurve)
        {
            return null;
        }

        DateTime finishedAt = context.FinishedAt ?? DateTime.Now;
        double? runTime = context.StartedAt.HasValue
            ? (finishedAt - context.StartedAt.Value).TotalSeconds
            : null;

        List<UploadTestItem> items = [];
        foreach (TestItemResult item in result.ItemResults)
        {
            items.Add(new UploadTestItem
            {
                ItemName = item.ItemName,
                Value = item.Value,
                StringValue = item.StringValue,
                IsOk = item.IsOk,
                IsJudged = item.IsJudged,
                Level = item.Level,
                Unit = item.Unit,
                MinValue = item.MinValue,
                MaxValue = item.MaxValue,
                Remark = item.Remark,
                ElapsedMs = item.ElapsedMs,
            });
        }

        TestResultUploadPayload payload = new()
        {
            OverallOk = result.OverallOk,
            OverallLevel = result.OverallLevel,
            SerialNumber = context.SerialNumber ?? string.Empty,
            StationNumber = $"{context.StationNumber}#工位",
            StationName = context.StationName,
            ArchiveName = context.ArchiveName,
            ModuleId = string.IsNullOrEmpty(context.ModuleId) ? null : context.ModuleId,
            FinishedAt = finishedAt,
            RunTimeSeconds = runTime,
            Operator = string.IsNullOrEmpty(context.OperatorName) ? null : context.OperatorName,
            AppVersion = AppInfoStore.Current.Version,
            Items = items,
            ExcludedChannelIds = plan?.ExcludedChannelIds ?? [],
        };

        TestResultUploadPayload assembled = plan is null ? payload : WithChannelViews(payload, plan);
        if (plan?.AllowedChannelIds is not null)
        {
            assembled = assembled with
            {
                AllowedChannelIds = [.. plan.AllowedChannelIds],
                ChannelViews = assembled.ChannelViews?.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value with { AllowedChannelIds = assembled.AllowedChannelIds },
                    StringComparer.OrdinalIgnoreCase),
            };
        }

        // 档案「浮点数精度」：上传项数值与本地落库/落盘 同口径收敛，
        // 避免同一批数据在本地与下游系统出现尾差（通道视图共用同一套取整）。
        return context.SavedValueDecimalPlaces is { } decimalPlaces
            ? RoundItemValues(assembled, decimalPlaces)
            : assembled;
    }

    /// <summary>
    /// 按小数位收敛载荷内测试项数值（值/上下限/标准值/耗时及全部通道视图；字符串型项无值不动）。
    /// 视图自身的 ChannelViews 恒为 null（防递归），因此一次映射即可覆盖全部通道。
    /// </summary>
    private static TestResultUploadPayload RoundItemValues(TestResultUploadPayload payload, int decimalPlaces) => payload with
    {
        Items = [.. payload.Items.Select(item => item with
        {
            Value = SavedValueRounding.RoundNullable(item.Value, decimalPlaces),
            MinValue = SavedValueRounding.RoundNullable(item.MinValue, decimalPlaces),
            MaxValue = SavedValueRounding.RoundNullable(item.MaxValue, decimalPlaces),
            StandardValue = SavedValueRounding.RoundNullable(item.StandardValue, decimalPlaces),
            ElapsedMs = SavedValueRounding.RoundNullable(item.ElapsedMs, decimalPlaces)
        })],
        ChannelViews = payload.ChannelViews?.ToDictionary(
            pair => pair.Key,
            pair => RoundItemValues(pair.Value, decimalPlaces),
            StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>按编排生成各通道视图；未知通道记 Warn 忽略（不影响其它通道）。</summary>
    private TestResultUploadPayload WithChannelViews(TestResultUploadPayload payload, UploadPlan plan)
    {
        Dictionary<string, TestResultUploadPayload> views = new(StringComparer.OrdinalIgnoreCase);
        foreach (UploadChannelPlan channelPlan in plan.Channels)
        {
            if (channelPlan is null)
            {
                continue;
            }

            if (!IsKnownChannel(channelPlan.ChannelId))
            {
                AppLogger.Warn($"上传编排出现未知通道 \"{channelPlan.ChannelId}\"，已忽略", "Upload", category: LogCategory.External);
                continue;
            }

            views[channelPlan.ChannelId] = BuildView(payload, channelPlan);
        }

        return views.Count == 0 ? payload : payload with { ChannelViews = views };
    }

    /// <summary>通道是否已知：有目录时以实际注册的通道为准，否则退回静态常量表。</summary>
    private bool IsKnownChannel(string? channelId) =>
        _catalog is null ? UploadChannelIds.IsKnown(channelId) : _catalog.IsKnown(channelId);

    /// <summary>构造单通道视图：Items 筛选/补充项/头部覆盖，视图自身不再持有视图。</summary>
    private static TestResultUploadPayload BuildView(TestResultUploadPayload payload, UploadChannelPlan plan)
    {
        // Items == null → 用全量项；空集合 → 本通道不发项目；ExtraItems 总在之后追加
        List<UploadTestItem> items = plan.Items is null
            ? [.. payload.Items]
            : [.. plan.Items.Select(ToUploadItem)];

        if (plan.ExtraItems is { Count: > 0 })
        {
            items.AddRange(plan.ExtraItems.Select(ToUploadItem));
        }

        UploadHeaderProjection? header = plan.Header;

        return payload with
        {
            OverallOk = header?.OverallOk ?? payload.OverallOk,
            OverallLevel = header?.OverallLevel ?? payload.OverallLevel,
            SerialNumber = header?.SerialNumber ?? payload.SerialNumber,
            StationNumber = header?.StationNumber ?? payload.StationNumber,
            StationName = header?.StationName ?? payload.StationName,
            ArchiveName = header?.ArchiveName ?? payload.ArchiveName,
            FinishedAt = header?.FinishedAt ?? payload.FinishedAt,
            RunTimeSeconds = header?.RunTimeSeconds ?? payload.RunTimeSeconds,
            Operator = header?.Operator ?? payload.Operator,
            AppVersion = header?.AppVersion ?? payload.AppVersion,
            Items = items,
            // 视图不得再持有视图表，否则 ForChannel 会递归到同一张表
            ChannelViews = null,
        };
    }

    /// <summary>编排投影 → 规范模型测试项</summary>
    private static UploadTestItem ToUploadItem(UploadItemProjection projection) => new()
    {
        ItemName = projection.ItemName,
        Value = projection.Value,
        StringValue = projection.StringValue,
        IsOk = projection.IsOk,
        IsJudged = projection.IsJudged,
        Level = projection.Level,
        Unit = projection.Unit,
        MinValue = projection.MinValue,
        MaxValue = projection.MaxValue,
        StandardValue = projection.StandardValue,
        Remark = projection.Remark,
        ElapsedMs = projection.ElapsedMs,
    };
}
