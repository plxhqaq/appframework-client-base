using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 数据采集器基础接口（非泛型）。
    /// 继承统一硬件设备契约 <see cref="IHardwareDevice"/>（连接状态 / 连接时间 / 日志缓冲 / 配置快照），
    /// 供 <see cref="IDataCollectorManager"/> 统一管理不同类型的采集器。
    /// </summary>
    public interface IDataCollector : IHardwareDevice
    {
    }
}
