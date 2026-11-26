using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 内置直通适配器。不做任何转换，将输入记录原样输出。
    /// 当采集器的输入输出类型相同且无需数据转换时使用。
    /// </summary>
    /// <typeparam name="T">数据类型</typeparam>
    public sealed class PassThroughAdapter<T> : IDataAdapter<T, T>
    {
        /// <inheritdoc />
        public Task<DataCollectorRecord<T>?> AdaptAsync(
            DataCollectorRecord<T> input,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<DataCollectorRecord<T>?>(input);
        }
    }
}
