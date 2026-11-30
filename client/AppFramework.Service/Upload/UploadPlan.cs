using AppFramework.Data.Processing.Models;

namespace AppFramework.Service.Upload
{
    // =====================================================================================
    //  需求2：测试模块自定义上传编排（阶段 D）
    //
    //  设计边界：
    //   · 编排是「模块」的职责：不同测试类型要上传的实际内容不同（项目集合、常量补充项、
    //     个别字段覆盖），模块最清楚自己产出了什么；
    //   · 通道保持协议职责：MES/IoT/DataSend/MQTT 的 Mapper 只读规范模型，不参与「发哪些项」的决策；
    //   · 本文件放在 AppFramework.Service —— AppFramework.Module（模块层）与
    //     AppFramework.Communication.Upload（上传层）都引用它，避免出现 Module → Upload 的反向依赖；
    //   · 缺省（模块未声明贡献 / BuildPlan 返回 null）时装配器走全量，行为与改造前完全一致。
    // =====================================================================================

    /// <summary>
    /// 上传编排输入：模块 <c>IModuleUploadContribution.BuildPlan</c> 的唯一入参。
    /// </summary>
    /// <param name="ModuleId">测试模块标识（与 HistoryRecord.ModuleId 同源）</param>
    /// <param name="StationNumber">工位号（1 起）</param>
    /// <param name="StationName">工位名称</param>
    /// <param name="SerialNumber">产品序列号（可为空）</param>
    /// <param name="ArchiveName">档案名（可为空，模块可按档案区分上传项）</param>
    /// <param name="FinishedAt">测试完成时间</param>
    /// <param name="ExecutionResult">数据链执行结果（模块据此挑选/排序实际产出的测试项）</param>
    public sealed record UploadPlanInput(
        string ModuleId,
        int StationNumber,
        string StationName,
        string? SerialNumber,
        string? ArchiveName,
        DateTime FinishedAt,
        GraphExecutionResult ExecutionResult);

    /// <summary>
    /// 单个测试项的编排投影（模块声明「要发什么」的最小单元）。
    /// </summary>
    public sealed record UploadItemProjection(
        string ItemName,
        double? Value,
        string? StringValue,
        bool IsOk,
        bool IsJudged,
        string? Level,
        string? Unit = null,
        double? MinValue = null,
        double? MaxValue = null,
        string? Remark = null,
        double? ElapsedMs = null,
        double? StandardValue = null)
    {
        /// <summary>从数据链执行结果中的测试项创建投影（模块筛选用）。</summary>
        public static UploadItemProjection From(TestItemResult item)
        {
            ArgumentNullException.ThrowIfNull(item);

            return new UploadItemProjection(
                item.ItemName,
                item.Value,
                item.StringValue,
                item.IsOk,
                item.IsJudged,
                item.Level,
                item.Unit,
                item.MinValue,
                item.MaxValue,
                item.Remark,
                item.ElapsedMs);
        }
    }

    /// <summary>
    /// 总结果/头部字段的覆盖投影：null 字段 = 保留装配器算出的原值（只覆盖模块明确指定的字段）。
    /// </summary>
    public sealed record UploadHeaderProjection
    {
        /// <summary>整体判定（null = 保留原值）</summary>
        public bool? OverallOk { get; init; }

        /// <summary>总等级文字（null = 保留原值）</summary>
        public string? OverallLevel { get; init; }

        /// <summary>产品序列号（null = 保留原值）</summary>
        public string? SerialNumber { get; init; }

        /// <summary>工位号文本（null = 保留原值）</summary>
        public string? StationNumber { get; init; }

        /// <summary>工位名称（null = 保留原值）</summary>
        public string? StationName { get; init; }

        /// <summary>档案名（null = 保留原值）</summary>
        public string? ArchiveName { get; init; }

        /// <summary>测试完成时间（null = 保留原值）</summary>
        public DateTimeOffset? FinishedAt { get; init; }

        /// <summary>测试耗时秒（null = 保留原值）</summary>
        public double? RunTimeSeconds { get; init; }

        /// <summary>操作员（null = 保留原值）</summary>
        public string? Operator { get; init; }

        /// <summary>程序版本号（null = 保留原值）</summary>
        public string? AppVersion { get; init; }
    }

    /// <summary>
    /// 单通道编排：模块为某个通道声明要上传的视图。
    /// </summary>
    /// <param name="ChannelId">通道标识（见 <see cref="UploadChannelIds"/>）</param>
    /// <param name="Items">测试项集合：null = 用装配器全量项；空集合 = 本通道不发项目</param>
    /// <param name="Header">头部覆盖：null = 原样</param>
    /// <param name="ExtraItems">补充项（常量/派生项，追加在 Items 之后）</param>
    public sealed record UploadChannelPlan(
        string ChannelId,
        IReadOnlyList<UploadItemProjection>? Items,
        UploadHeaderProjection? Header = null,
        IReadOnlyList<UploadItemProjection>? ExtraItems = null);

    /// <summary>
    /// 一次测试结果的上传编排：按通道给出的视图清单（空 = 模块不做编排，走全量）。
    /// </summary>
    public sealed record UploadPlan(
        IReadOnlyList<UploadChannelPlan> Channels,
        IReadOnlyList<string>? AllowedChannelIds = null)
    {
        /// <summary>明确禁用的通道；优先级高于缺省全量回退。</summary>
        public IReadOnlyList<string> ExcludedChannelIds { get; init; } = [];

        /// <summary>空编排（等价于「不改动」）</summary>
        public static UploadPlan Empty { get; } = new([]);
    }

    /// <summary>
    /// 上传通道标识常量（与 <c>IResultUploadChannel.ChannelId</c> 一致；模块编排用，避免硬编码字符串）。
    /// </summary>
    public static class UploadChannelIds
    {
        /// <summary>MES 装备测试结果接口</summary>
        public const string Mes = "MES";

        /// <summary>MES 过站数据上报接口（SyncSNCheckResult）</summary>
        public const string MesSendValue = "MESSendValue";

        /// <summary>IoT 数据采集接口</summary>
        public const string IoT = "IoT";

        /// <summary>数采文件接口</summary>
        public const string DataSend = "DataSend";

        /// <summary>MQTT 上报</summary>
        public const string Mqtt = "MQTT";

        /// <summary>MES UploadData 接口（四个电阻家族模块各自独立路由）</summary>
        public const string MesRelay = "MESRelay";

        /// <summary>全部已知通道（顺序与调度器遍历无关，仅用于校验/诊断）</summary>
        public static IReadOnlyList<string> All { get; } = [Mes, MesSendValue, IoT, DataSend, Mqtt, MesRelay];

        /// <summary>是否为已知通道（未知通道的编排由装配器记 Warn 并忽略）</summary>
        public static bool IsKnown(string? channelId) =>
            !string.IsNullOrWhiteSpace(channelId)
            && All.Contains(channelId, StringComparer.OrdinalIgnoreCase);
    }
}
