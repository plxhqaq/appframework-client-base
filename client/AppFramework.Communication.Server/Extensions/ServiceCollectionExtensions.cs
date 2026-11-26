using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Communication.Server.Extensions;

/// <summary>
/// 服务器连接层 DI 注册（ST-11）。宿主在 <c>ConfigureServices</c> 调用 <see cref="AddServerGateway"/>，
/// 组合根负责在启动时后台 <c>ConnectAsync</c>、退出时随容器释放 <c>Dispose</c>。
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddServerGateway(this IServiceCollection services)
    {
        services.AddSingleton<DeviceIdentityProvider>();
        // M2.1：权限清单上报复用网关单例内的 HttpClient（测试可经 internal 构造换假 Handler）。
        services.AddSingleton<IServerGateway>(sp => new ServerGateway(
            sp.GetRequiredService<DeviceIdentityProvider>(),
            new ClientPermissionManifestClient(new HttpClient { Timeout = TimeSpan.FromSeconds(20) })));
        services.AddSingleton<ServerFeatureGate>(sp => new ServerFeatureGate(sp.GetRequiredService<IServerGateway>()));
        // ST-12 检查更新/分支/安装包下载客户端（复用网关的设备级 JWT 与基地址）
        services.AddSingleton<UpdateClient>(sp => new UpdateClient(sp.GetRequiredService<IServerGateway>()));
        // ST-13 配置/档案备份 REST 客户端（上传/列表/下载校验；同鉴权与基地址口径）
        services.AddSingleton<BackupClient>(sp => new BackupClient(sp.GetRequiredService<IServerGateway>()));
        // ST-14 客户端文档清单/本体 REST 客户端（同鉴权与基地址口径；失败以结果对象表达）
        services.AddSingleton<DocumentClient>(sp => new DocumentClient(sp.GetRequiredService<IServerGateway>()));
#if LICENSE_GUARD
        // 软件授权在线校验客户端（可选能力）：与上面几个客户端同构；关闭 LicenseGuard 时该类型整文件不编译，
        // 因此这行注册也必须一并裁掉，否则解除引用时 CS0246。
        services.AddSingleton<LicenseClient>(sp => new LicenseClient(
            sp.GetRequiredService<IServerGateway>(),
            sp.GetRequiredService<DeviceIdentityProvider>()));
#endif
        return services;
    }
}
