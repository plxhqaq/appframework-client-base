using AppFramework.Core.MessageBus;
using AppFramework.FiniteStateMachine.Extensions;
using AppFramework.Hardware.ControlCard.Extensions;
using AppFramework.Hardware.PLC.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Service.Station.Extensions
{
    /// <summary>
    /// 测试工位系统服务注册扩展方法。
    /// 一次调用完成消息总线、运动控制、PLC、状态机与工位管理的全部注册
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册测试工位系统全部子系统：
        /// 消息总线（<see cref="IMessageBus"/>）、运动控制（<see cref="Hardware.ControlCard.Abstractions.IMotionControlCardManager"/>）、
        /// PLC 通讯（<see cref="Hardware.PLC.Abstractions.IPlcManager"/>）、
        /// 状态机（<see cref="FiniteStateMachine.Abstractions.IStateMachineManager"/>）与工位管理（<see cref="IStationManager"/>）。
        /// 调用后需通过各子系统的 Add* 方法注册具体硬件与状态机实现
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddTestStationSystem(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            // 消息总线：子系统间通讯
            services.AddMessageBus();

            // 三个子系统基础设施
            services.AddMotionControl();
            services.AddPlcCommunication();
            services.AddFiniteStateMachine();

            // 工位管理器
            services.TryAddSingleton<StationManager>();
            services.TryAddSingleton<IStationManager>(provider => provider.GetRequiredService<StationManager>());

            return services;
        }
    }
}
