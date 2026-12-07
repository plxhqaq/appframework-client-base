using AppFramework.Communication.Upload.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Communication.Upload.Extensions;

/// <summary>
/// 测试结果上传体系的 DI 注册扩展（E3）。
/// 组合根调用 AddResultUpload() 后，6 个通道 + 通道目录 + 调度器 + 组装器均可注入。
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddResultUpload(this IServiceCollection services)
    {
        // 组装器 + 调度器（单例）
        services.AddSingleton<ResultUploadPayloadAssembler>();
        services.AddSingleton<ResultUploadDispatcher>();

        // 6 个上传通道（注册为 IResultUploadChannel 集合供调度器遍历）
        services.AddSingleton<IResultUploadChannel, MesSendValueResultUploadChannel>();
        services.AddSingleton<IResultUploadChannel, MesResultUploadChannel>();
        services.AddSingleton<IResultUploadChannel, IoTResultUploadChannel>();
        services.AddSingleton<IResultUploadChannel, DataSendResultUploadChannel>();
        services.AddSingleton<IResultUploadChannel, MqttResultUploadChannel>();
        services.AddSingleton<IResultUploadChannel, MesRelayResultUploadChannel>();

        // 通道目录：依赖上面的通道集合，必须用 AddSingleton（否则集合被追加的实现会被 TryAdd 吃掉）
        services.AddSingleton<IUploadChannelCatalog, UploadChannelCatalog>();

        // 上传失败缓存重发（框架级能力）：存储 + 后台重发服务。
        // 是否生效由 UploadRetry.json 的 Enabled 与 ChannelIds 决定，默认不接管任何通道。
        services.AddSingleton<UploadRetry.IUploadRetryStore, UploadRetry.FileUploadRetryStore>();
        services.AddSingleton<UploadRetry.UploadRetryService>();

        return services;
    }
}
