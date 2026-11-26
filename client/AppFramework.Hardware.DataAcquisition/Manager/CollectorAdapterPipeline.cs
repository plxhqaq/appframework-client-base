using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.Manager
{
    /// <summary>
    /// 采集器-适配器管道。负责将采集器产出的数据经适配器转换后
    /// 经通用换算层应用换算（系数 + 清零值），再发布到事件总线。
    /// 每种 (TInput → TOutput) 组合对应一个管道实例，由插件工厂在创建采集器时组装。
    /// 构造时若采集器继承 <see cref="DataCollectorBase{TInput}"/>，
    /// 会自动将 <see cref="HandleDataAsync"/> 注入为采集器的发布处理器，
    /// 使其 PublishAsync 调用直接进入本管道。
    /// </summary>
    /// <typeparam name="TInput">采集器输出的原始数据类型</typeparam>
    /// <typeparam name="TOutput">适配器转换后的目标数据类型</typeparam>
    public sealed class CollectorAdapterPipeline<TInput, TOutput>
    {
        private readonly IDataCollector<TInput> _collector;
        private readonly IDataAdapter<TInput, TOutput> _adapter;
        private readonly IDataEventBus<TOutput> _eventBus;
        private readonly IScalingLayer<TOutput> _scaling;

        public CollectorAdapterPipeline(
            IDataCollector<TInput> collector,
            IDataAdapter<TInput, TOutput> adapter,
            IDataEventBus<TOutput> eventBus,
            IScalingLayer<TOutput> scaling)
        {
            _collector = collector ?? throw new ArgumentNullException(nameof(collector));
            _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
            _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
            _scaling = scaling ?? throw new ArgumentNullException(nameof(scaling));

            // 将本管道的数据处理入口注入采集器基类，打通 采集器 → 管道 → 事件总线 的发布链路
            if (collector is DataCollectorBase<TInput> baseCollector)
            {
                baseCollector.SetPublishHandler(HandleDataAsync);
            }
        }

        /// <summary>
        /// 管道持有的采集器实例
        /// </summary>
        public IDataCollector<TInput> Collector => _collector;

        /// <summary>
        /// 处理采集器产出的数据：经适配器转换、通用换算层应用换算后发布到事件总线。
        /// 由 <see cref="DataCollectorBase{TInput}.PublishAsync"/> 经注入的委托调用。
        /// </summary>
        /// <param name="record">采集器输出的原始数据记录</param>
        /// <param name="cancellationToken">取消令牌</param>
        public async Task HandleDataAsync(DataCollectorRecord<TInput> record, CancellationToken cancellationToken = default)
        {
            DataCollectorRecord<TOutput>? adapted = await _adapter
                .AdaptAsync(record, cancellationToken)
                .ConfigureAwait(false);

            if (adapted is not null)
            {
                // 通用换算层：发布进事件总线前统一应用换算系数与清零值
                adapted = _scaling.Apply(adapted);

                await _eventBus
                    .PublishAsync(adapted, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }
}
