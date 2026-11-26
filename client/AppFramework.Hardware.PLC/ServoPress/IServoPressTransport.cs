// ============================================================================
//  文件：IServoPressTransport.cs
//  说明：伺服压机专用通讯传输抽象（压机实际用到的寄存器读写子集）。
//        压机物理链路是一台 Modbus-RTU 从站，但模块侧不应感知「PLC 客户端」这一
//        完整语义（点动/手自动切换/位读写/零点设置等 PLC 专用操作与本设备无关）。
//        本接口只暴露压机读写所需：泛型读/写、批量读、连接状态；生命周期（连接/
//        断开/状态/日志/配置快照）由基接口 <see cref="IHardwareDevice"/> 提供。
//        IPlcClient 继承本接口，故现有 RTU 客户端与 PlcAccessGuard 天然即 transport，
//        无需新增实现；压机模块一律以本接口取用，实现与 PLC 连接层的解耦。
// ============================================================================

using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.PLC.ServoPress;

/// <summary>
/// 伺服压机通讯传输：寄存器级读写子集 + 硬件设备生命周期。
/// 模块侧（上下文/采样器/参数下发器/状态机/调试页）只依赖本接口，不再引用 <c>IPlcClient</c>。
/// </summary>
public interface IServoPressTransport : IHardwareDevice
{
    /// <summary>是否已连接（派生自 <see cref="IHardwareDevice.State"/>）</summary>
    bool IsConnected { get; }

    /// <summary>
    /// 泛型读取寄存器值。
    /// </summary>
    /// <typeparam name="T">读取类型（bool、short、int、float、double、string）</typeparam>
    /// <param name="address">寄存器地址，格式由具体实现定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>读取到的值</returns>
    Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default);

    /// <summary>
    /// 泛型写入寄存器值。
    /// </summary>
    /// <typeparam name="T">写入类型（bool、short、int、float、double、string）</typeparam>
    /// <param name="address">寄存器地址</param>
    /// <param name="value">写入值</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default);

    /// <summary>
    /// 批量读取多个离散寄存器的当前值。
    /// </summary>
    /// <param name="addresses">寄存器地址集合</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>地址到值的映射，读取失败的地址不包含在结果中</returns>
    Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default);
}
