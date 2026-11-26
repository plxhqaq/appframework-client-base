// ============================================================================
//  文件：ModuleInfrastructureServiceCollectionExtensions.cs
//  说明：G6-8（B1）基础设施注册上移组合根。
//        此前采集/PLC/状态机/数据处理/档案这 6 项基础设施由每个模块的 AddXxxSystem() 各自
//        重复调用（TorqueTest 与 VirtualPosition 各一份），靠 TryAdd 幂等 + 先到先得兜住，
//        并曾引发声明式贡献转写后的重复登记（见 DataProcessingToolRegistryTransplantTests）。
//        现上移到宿主统一注册一次；模块描述符只声明自己那部分服务（状态机工厂等）。
//        仍保留 TryAdd 语义（幂等），便于单测或后续按需重复调用。
// ============================================================================

using AppFramework.Data.Processing.Extensions;
using AppFramework.FiniteStateMachine.Extensions;
using AppFramework.Hardware.DataAcquisition.Extensions;
using AppFramework.Hardware.PLC.Extensions;
using AppFramework.Service.Profile.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Extensions
{
    /// <summary>
    /// 测试模块共享基础设施的组合根注册入口。
    /// </summary>
    public static class ModuleInfrastructureServiceCollectionExtensions
    {
        /// <summary>
        /// 注册全部测试模块共享的基础设施（采集/PLC/状态机/数据处理/内置工具/档案）。
        /// 由组合根调用一次，取代此前每个模块 AddXxxSystem 内部的重复调用。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddModuleInfrastructure(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.AddDataAcquisition();            // IDataEventBus<>/IDataCollectorManager
            services.AddPlcCommunication();           // IPlcManager
            services.AddFiniteStateMachine();         // IStateMachineManager
            services.AddDataProcessing();             // ProcessingGraphEngine 等
            services.AddBuiltinDataProcessingTools(); // 全部内置数据处理工具
            services.AddProfileSystem();              // IProfileManager + ProfileOptions 聚合管道

            return services;
        }
    }
}
