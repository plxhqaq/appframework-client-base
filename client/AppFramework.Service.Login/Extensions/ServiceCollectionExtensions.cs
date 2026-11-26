using AppFramework.Service.Login.OperationLog;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Service.Login.Extensions;

/// <summary>登录服务层 DI 注册（ST-10）。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>注册 <see cref="ILoginService"/>。单例：与 SysSharedResources 同寿命，持有临时会话状态。</summary>
    public static IServiceCollection AddLoginService(this IServiceCollection services)
    {
        services.AddSingleton<ILoginService, LoginService>();
        // ST-15 操作日志：单例，后台队列按天落盘 jsonl（依赖已注册的 SysSharedResources 取当前操作者身份）。
        services.AddSingleton<IOperationLogService, OperationLogService>();
        return services;
    }
}
