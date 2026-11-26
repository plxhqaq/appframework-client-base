using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 泛型数据采集器接口。
    /// 继承 <see cref="IDataCollector"/> 的生命周期管理能力，
    /// 并定义强类型数据发布入口。采集器实现类在内部自行决定采集频率和触发方式
    /// （定时轮询、硬件中断、事件回调等），采集到数据后调用 <see cref="PublishAsync"/> 推送。
    /// </summary>
    /// <typeparam name="TOutput">采集产出的数据类型</typeparam>
    public interface IDataCollector<TOutput> : IDataCollector
    {
        /// <summary>
        /// 将采集到的数据记录发布到管道（经适配器处理后进入事件总线）。
        /// 由采集器实现类在采集到数据后调用。
        /// </summary>
        /// <param name="record">采集数据记录</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task PublishAsync(DataCollectorRecord<TOutput> record, CancellationToken cancellationToken = default);
    }
}
