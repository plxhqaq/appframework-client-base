using AppFramework.Data.Service.History;
using AppFramework.Data.Service.SysUserManage;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Data.Service
{
    public static class ServiceCollectionExtesion
    {
        public static IServiceCollection AddBusinessServices(this IServiceCollection services)
        {
            // 历史记录服务
            services.AddSingleton<IHistoryRecordService, HistoryRecordService>();
            // 用户服务
            services.AddSingleton<ISysUserService, SysUserService>();
            return services;
        }
    }
}
