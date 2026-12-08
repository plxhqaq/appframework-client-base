using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.History;
using AppFramework.Entity.History.Base;
using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration;

/// <summary>
/// 重测限制闸口：按软件设置（开关/次数/时间窗/模式）查询当前模块下该码的历史记录并判定。
/// 开关关闭时直接放行；历史查询失败按拒绝处理并记错误日志（宁可停机也不静默放行）。
/// </summary>
public sealed class RetestLimitGate : IRetestLimitGate
{
    private readonly IConfigManager _configManager;
    private readonly IHistoryRecordService _historyRecords;

    public RetestLimitGate(IConfigManager configManager, IHistoryRecordService historyRecords)
    {
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _historyRecords = historyRecords ?? throw new ArgumentNullException(nameof(historyRecords));
    }

    /// <inheritdoc />
    public async Task<RetestLimitDecision> EvaluateAsync(
        string barcode,
        string moduleId,
        CancellationToken cancellationToken = default)
    {
        SoftwareSettings settings = _configManager.Get<SoftwareSettings>();
        if (!settings.EnableRetestLimit)
        {
            return RetestLimitDecision.Allow();
        }

        if (string.IsNullOrWhiteSpace(barcode) || string.IsNullOrWhiteSpace(moduleId))
        {
            return RetestLimitDecision.Allow();
        }

        int limit = Math.Max(1, settings.RetestLimitCount);
        int hours = Math.Clamp(settings.RetestLimitHours, 1, 8760);
        DateTime since = DateTime.Now.AddHours(-hours);

        ServiceOperateResult<RetestWindowSnapshot> snapshot = await _historyRecords
            .GetRetestWindowSnapshotAsync(barcode.Trim(), moduleId, since, cancellationToken)
            .ConfigureAwait(false);

        if (!snapshot.IsSuccess)
        {
            AppLogger.Error(
                $"重测限制校验失败，已按拒绝处理：{snapshot.Message}",
                snapshot.Exception,
                "Integration",
                category: LogCategory.Config);
            return RetestLimitDecision.Deny($"重测限制校验失败：{snapshot.Message}");
        }

        RetestLimitWindow window = new(
            snapshot.Data.TotalCount,
            snapshot.Data.OkCount,
            snapshot.Data.NgCount,
            snapshot.Data.HasLatestRecord,
            snapshot.Data.LatestResult == ResultType.OK);

        if (!RetestLimitPolicy.IsExceeded(settings.RetestLimitMode, limit, window))
        {
            return RetestLimitDecision.Allow();
        }

        return RetestLimitDecision.Deny(BuildMessage(settings.RetestLimitMode, limit, hours, window));
    }

    private static string BuildMessage(RetestLimitMode mode, int limit, int hours, RetestLimitWindow window) => mode switch
    {
        RetestLimitMode.All =>
            $"重测限制：近 {hours} 小时内该码已测试 {window.TotalCount} 次，已达上限 {limit} 次",
        RetestLimitMode.QualifiedOnly =>
            $"重测限制：近 {hours} 小时内该码合格 {window.QualifiedCount} 次，已达上限 {limit} 次",
        RetestLimitMode.UnqualifiedOnly =>
            $"重测限制：近 {hours} 小时内该码不合格 {window.UnqualifiedCount} 次，已达上限 {limit} 次",
        _ => window.LatestIsQualified
            ? $"重测限制：近 {hours} 小时内该码最新一次测试为合格，不允许重测"
            : $"重测限制：近 {hours} 小时内该码不合格 {window.UnqualifiedCount} 次，已达上限 {limit} 次",
    };
}
