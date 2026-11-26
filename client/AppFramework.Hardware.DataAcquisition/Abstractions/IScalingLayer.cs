// ============================================================================
//  文件：IScalingLayer.cs
//  说明：通用换算层契约。数据发布进事件总线前，由管道统一调用换算层应用
//        换算系数与清零值，保证应用内所有消费方（工位状态机、调试页、
//        数据处理管道等）看到统一的换算后物理值。
// ============================================================================

using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 通用换算层契约：对即将发布进事件总线的数据记录应用换算。
    /// 由 <see cref="Manager.CollectorAdapterPipeline{TInput, TOutput}"/> 在适配器转换后、
    /// 发布前统一调用；每种数据类型 <typeparamref name="T"/> 可注册各自的换算实现，
    /// 未注册时由 <see cref="NullScalingLayer{T}"/> 直通兜底。
    /// </summary>
    /// <typeparam name="T">数据类型</typeparam>
    public interface IScalingLayer<T>
    {
        /// <summary>对数据记录应用换算（返回换算后记录，不可为 null）</summary>
        DataCollectorRecord<T> Apply(DataCollectorRecord<T> record);
    }

    /// <summary>空换算层：不做任何换算，原样返回（数据类型未注册换算实现时的缺省兜底）</summary>
    /// <typeparam name="T">数据类型</typeparam>
    internal sealed class NullScalingLayer<T> : IScalingLayer<T>
    {
        /// <inheritdoc />
        public DataCollectorRecord<T> Apply(DataCollectorRecord<T> record) => record;
    }
}
