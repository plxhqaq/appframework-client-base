using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 泛型数据采集器抽象基类。
    /// 继承 <see cref="HardwareDeviceBase"/> 获得统一硬件契约（连接状态机 / 内存日志缓冲 /
    /// 配置快照，连接与断开由基类模板驱动，子类仅实现 IO 启停核心逻辑），
    /// 实现 <see cref="IDataCollector{TOutput}.PublishAsync"/> 的默认管道转发：
    /// <see cref="CollectorAdapterPipeline{TInput, TOutput}"/> 构造时会自动注入发布处理器，
    /// 子类采集到数据后直接调用 <see cref="PublishAsync"/> 即可将数据经适配器送入事件总线，
    /// 无需感知管道的存在。
    /// 未接入管道时（如独立使用或单元测试）调用 <see cref="PublishAsync"/> 为空操作。
    /// </summary>
    /// <typeparam name="TOutput">采集产出的数据类型</typeparam>
    public abstract class DataCollectorBase<TOutput> : HardwareDeviceBase, IDataCollector<TOutput>
    {
        private Func<DataCollectorRecord<TOutput>, CancellationToken, Task>? _publishHandler;

        /// <param name="name">采集器实例名（全局唯一）</param>
        /// <param name="typeId">插件类型标识（与 CollectorConfig.TypeId 匹配）</param>
        /// <param name="displayTypeKey">类型显示名本地化资源键</param>
        protected DataCollectorBase(string name, string typeId, string displayTypeKey)
            : base(name, typeId, displayTypeKey, HardwareCategory.Collector)
        {
        }

        /// <summary>
        /// 由管道在构造时注入发布处理器（internal，外部无法伪造）。
        /// </summary>
        /// <param name="handler">发布处理委托</param>
        internal void SetPublishHandler(Func<DataCollectorRecord<TOutput>, CancellationToken, Task> handler)
        {
            _publishHandler = handler;
        }

        /// <inheritdoc />
        public Task PublishAsync(DataCollectorRecord<TOutput> record, CancellationToken cancellationToken = default)
        {
            return _publishHandler?.Invoke(record, cancellationToken) ?? Task.CompletedTask;
        }
    }
}
