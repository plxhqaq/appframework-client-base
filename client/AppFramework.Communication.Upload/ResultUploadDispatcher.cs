using AppFramework.Communication.Upload.Models;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Upload;

/// <summary>
/// 结果上传调度器：测试完成后遍历所有已注册通道，对启用的通道执行上传。
/// 设计原则：绝不阻塞测试流程——单通道失败只记日志，不影响其他通道。
/// 需求2：调度前按模块上传编排取本通道视图（无编排/无该通道视图时即全量载荷）。
/// </summary>
public sealed class ResultUploadDispatcher
{
    private readonly IEnumerable<IResultUploadChannel> _channels;
    private readonly Core.Config.Service.IConfigManager _config;

    public ResultUploadDispatcher(IEnumerable<IResultUploadChannel> channels, Core.Config.Service.IConfigManager config)
    {
        _channels = channels;
        _config = config;
    }

    /// <summary>
    /// 向所有启用的通道分发上传载荷。整体异常隔离，绝不向调用方抛异常。
    /// </summary>
    public async Task DispatchAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        // 总开关检查
        if (!_config.Get<Core.Config.Model.Configuration.SoftwareSettings>().EnableResultUpload)
        {
            return;
        }

        int attempted = 0;
        int failed = 0;
        List<string> failedChannels = [];

        foreach (IResultUploadChannel channel in _channels)
        {
            if (!channel.IsEnabled || payload.IsChannelExcluded(channel.ChannelId) || !payload.IsChannelAllowed(channel.ChannelId))
            {
                continue;
            }

            attempted++;
            try
            {
                // 模块编排已按通道预投影；无视图时 ForChannel 原样返回全量载荷（改造前行为）
                await channel.UploadAsync(payload.ForChannel(channel.ChannelId), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failed++;
                failedChannels.Add(channel.ChannelId);
                AppLogger.Error($"[{channel.ChannelId}] 上传异常：{ex.Message}", ex, "Upload", category: LogCategory.External);
            }
        }

        // 一次测试只落一条汇总（各通道细节由通道自己或传输层记录），避免逐通道刷屏
        if (attempted == 0)
        {
            return;
        }

        if (failed == 0)
        {
            AppLogger.Info($"结果上传完成：SN={payload.SerialNumber}，{attempted} 个通道均无异常", "Upload", category: LogCategory.External);
        }
        else
        {
            AppLogger.Warn(
                $"结果上传完成：SN={payload.SerialNumber}，{attempted} 个通道，异常 {failed} 个（{string.Join("、", failedChannels)}）",
                "Upload",
                category: LogCategory.External);
        }
    }
}
