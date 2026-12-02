using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Server;

/// <summary>
/// 出厂内置的设备接入凭据与首启探测：
/// 首次启动把 <see cref="AppKey"/>/<see cref="ApiKey"/> 种进 <see cref="ServerConnectionSettings"/>，
/// 并用与网关同口径的 M2M 令牌请求探测一次服务器连通性；成功保留 <c>Enabled=true</c>，
/// 失败（无网络、服务器未部署等）把开关关闭，后续启动不再探测。
/// <para>
/// 只处理「两项凭据都为空」的全新配置：安装器/现场已写入的凭据与开关一律尊重，不覆盖、不探测。
/// 探测结果与一次性标记都写在本机配置中，不写日志中的密钥原文。
/// </para>
/// </summary>
public static class BuiltInServerProvisioning
{
    /// <summary>内置应用键（与平台管理台「设备接入」应用一致）。</summary>
    public const string AppKey = "appframework-client";

    /// <summary>内置应用 API Key（仅存本机配置；泄露等同于该应用的设备权限）。</summary>
    public const string ApiKey = "afk_be658f860bf5_ff97a5dc2835ff7e7baddf39f9d08e01877988088066eeed";

    private const string MarkerSection = "ServerConnection";
    private const string MarkerKey = "BuiltInCredentialsProbed";
    private const string LogSource = "ServerGateway";

    /// <summary>
    /// 启动早期（网关连接之前）调用：首次启动种入内置凭据并探测一次，探测结论决定服务器连接开关。
    /// 全程尽力而为：任何异常都只记录并返回，绝不阻断启动；取消时不落结论，下次启动重试。
    /// </summary>
    public static Task<bool> ApplyOnceAsync(IConfigManager configManager, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configManager);
        return ApplyOnceAsync(configManager, ServerConnectionProbe.TestAsync, cancellationToken);
    }

    internal static async Task<bool> ApplyOnceAsync(
        IConfigManager configManager,
        Func<ServerConnectionSettings, CancellationToken, Task<ServerConnectionProbeResult>> probe,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(probe);

        if (configManager.GetValue(MarkerSection, MarkerKey) is bool applied && applied)
        {
            return configManager.Get<ServerConnectionSettings>().Enabled;
        }

        try
        {
            ServerConnectionSettings settings = configManager.Get<ServerConnectionSettings>();
            bool hasAppKey = !string.IsNullOrWhiteSpace(settings.AppKey);
            bool hasApiKey = !string.IsNullOrWhiteSpace(settings.ApiKey);

            if (hasAppKey && hasApiKey)
            {
                // 安装器或现场已配置凭据：开关由既有配置决定，不由首启探测改写。
                MarkCompleted(configManager);
                return settings.Enabled;
            }

            if (hasAppKey || hasApiKey)
            {
                AppLogger.Warn(
                    "服务器连接凭据只配置了 AppKey/ApiKey 其中一项，跳过内置凭据播种（请补全后重连）。",
                    LogSource,
                    category: LogCategory.Config);
                MarkCompleted(configManager);
                return settings.Enabled;
            }

            settings.AppKey = AppKey;
            settings.ApiKey = ApiKey;
            settings.Enabled = true;
            configManager.Set(settings);

            ServerConnectionProbeResult result = await probe(settings, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            settings.Enabled = result.Success;
            configManager.Set(settings);
            MarkCompleted(configManager);

            if (result.Success)
            {
                AppLogger.Info(
                    $"首次启动服务器连接探测成功，已启用服务器连接：{settings.BaseUrl}",
                    LogSource,
                    category: LogCategory.External);
            }
            else
            {
                AppLogger.Warn(
                    $"首次启动服务器连接探测失败（{result.Failure}），已关闭服务器连接开关：{settings.BaseUrl}",
                    LogSource,
                    category: LogCategory.External);
            }

            return result.Success;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"首次启动服务器连接配置失败（忽略，按现有配置继续）：{ex.Message}", LogSource, category: LogCategory.Config);
            return configManager.Get<ServerConnectionSettings>().Enabled;
        }
    }

    private static void MarkCompleted(IConfigManager configManager) =>
        configManager.SetValue(MarkerSection, MarkerKey, true);
}
