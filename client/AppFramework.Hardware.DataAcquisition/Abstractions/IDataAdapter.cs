using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 泛型数据适配器接口。
    /// 负责将采集器输出的原始数据转换、过滤或增强为目标格式，
    /// 输入输出类型完全解耦，支持链式组合。
    /// </summary>
    /// <typeparam name="TInput">输入数据类型（来自采集器）</typeparam>
    /// <typeparam name="TOutput">输出数据类型（进入事件总线）</typeparam>
    public interface IDataAdapter<TInput, TOutput>
    {
        /// <summary>
        /// 将输入的采集记录转换为输出记录。
        /// 可返回 null 表示丢弃该条数据（不发布到事件总线）。
        /// </summary>
        /// <param name="input">输入记录</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>转换后的记录，或 null 表示丢弃</returns>
        Task<DataCollectorRecord<TOutput>?> AdaptAsync(
            DataCollectorRecord<TInput> input,
            CancellationToken cancellationToken = default);
    }
}
