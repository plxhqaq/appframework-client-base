namespace AppFramework.Communication.Upload.Models;

/// <summary>
/// 测试结果上传规范模型（通道无关，唯一内部表示）。
/// 由 <see cref="ResultUploadPayloadAssembler"/> 从测试上下文组装，
/// 经 <see cref="IUploadPayloadMapper{TRequest}"/> 映射为各通道请求对象。
/// </summary>
public sealed record TestResultUploadPayload
{
    // ── 总结果 ──

    /// <summary>整体判定 OK/NG（来源：GraphExecutionResult.OverallOk）</summary>
    public required bool OverallOk { get; init; }

    /// <summary>总等级文字（可为 null，来源：GraphExecutionResult.OverallLevel）</summary>
    public string? OverallLevel { get; init; }

    // ── 测试相关信息 ──

    /// <summary>产品序列号</summary>
    public required string SerialNumber { get; init; }

    /// <summary>工位号文本（如 "1#工位"）</summary>
    public required string StationNumber { get; init; }

    /// <summary>工位名称</summary>
    public required string StationName { get; init; }

    /// <summary>档案名（测试配方/程序名）</summary>
    public string? ArchiveName { get; init; }

    /// <summary>测试类型模块标识（与 HistoryRecord.ModuleId 同源，供下游系统区分测试类型）</summary>
    public string? ModuleId { get; init; }

    /// <summary>测试完成时间</summary>
    public required DateTimeOffset FinishedAt { get; init; }

    /// <summary>测试耗时秒</summary>
    public double? RunTimeSeconds { get; init; }

    /// <summary>操作员（与 HistoryRecord.OperatorName 同源，来源：TestResultPersistenceContext.OperatorName）</summary>
    public string? Operator { get; init; }

    /// <summary>分支标识</summary>
    public string? Branch { get; init; }

    /// <summary>框架/程序版本号</summary>
    public string? AppVersion { get; init; }

    // ── 数据链测试项明细 ──

    /// <summary>测试项集合（从 GraphExecutionResult.ItemResults 映射）</summary>
    public required IReadOnlyList<UploadTestItem> Items { get; init; }

    // ── 模块编排视图（需求2）──

    /// <summary>
    /// 按通道预投影的视图（模块上传编排产出）；null/缺省 = 使用本实例（全量）。
    /// 视图实例自身的本属性必须为 null，避免递归。
    /// </summary>
    public IReadOnlyDictionary<string, TestResultUploadPayload>? ChannelViews { get; init; }

    /// <summary>模块允许的通道；null = 不限制，空集合 = 禁止全部通道。</summary>
    public IReadOnlyList<string>? AllowedChannelIds { get; init; }

    /// <summary>模块明确禁用的通道；优先级高于缺省全量回退。</summary>
    public IReadOnlyList<string> ExcludedChannelIds { get; init; } = [];

    public bool IsChannelAllowed(string channelId) =>
        AllowedChannelIds is null || AllowedChannelIds.Contains(channelId, StringComparer.OrdinalIgnoreCase);

    public bool IsChannelExcluded(string channelId) =>
        !string.IsNullOrEmpty(channelId)
        && ExcludedChannelIds.Contains(channelId, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 取指定通道的视图：无编排或无该通道视图时原样返回本实例（= 全量，行为与改造前一致）。
    /// </summary>
    /// <param name="channelId">通道标识（<c>IResultUploadChannel.ChannelId</c>）</param>
    public TestResultUploadPayload ForChannel(string channelId) =>
        ChannelViews is not null
        && !string.IsNullOrEmpty(channelId)
        && ChannelViews.TryGetValue(channelId, out TestResultUploadPayload? view)
            ? view
            : this;
}

/// <summary>
/// 规范模型中的单个测试项（数据链输出节点结果）。
/// </summary>
public sealed record UploadTestItem
{
    /// <summary>测试项名称</summary>
    public required string ItemName { get; init; }

    /// <summary>判定值（数值型有值；字符串型为 null）</summary>
    public double? Value { get; init; }

    /// <summary>字符串型测试项原始值</summary>
    public string? StringValue { get; init; }

    /// <summary>判定是否通过</summary>
    public bool IsOk { get; init; }

    /// <summary>是否参与了判定</summary>
    public bool IsJudged { get; init; }

    /// <summary>命中等级（可为 null）</summary>
    public string? Level { get; init; }

    /// <summary>单位（模块自持结果填写；null/空 = 无单位）</summary>
    public string? Unit { get; init; }

    /// <summary>判定下限（null = 未声明）</summary>
    public double? MinValue { get; init; }

    /// <summary>判定上限（null = 未声明）</summary>
    public double? MaxValue { get; init; }

    /// <summary>目标值/标准值（null = 未声明；MES UploadData 可据此避免用上下限中点替代真实标准值）</summary>
    public double? StandardValue { get; init; }

    /// <summary>备注（null = 无备注）</summary>
    public string? Remark { get; init; }

    /// <summary>该测试项耗时(ms)（null = 未统计）</summary>
    public double? ElapsedMs { get; init; }

    /// <summary>获取显示值（数值优先，否则字符串）</summary>
    public string DisplayValue => Value?.ToString("G") ?? StringValue ?? string.Empty;
}
