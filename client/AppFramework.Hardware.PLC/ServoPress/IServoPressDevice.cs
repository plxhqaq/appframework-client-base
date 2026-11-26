// ============================================================================
//  文件：IServoPressDevice.cs
//  说明：伺服压机设备接口。在通用硬件接口（IHardwareDevice）之上补充
//        「压机通讯传输」与「设备参数负载」两项能力：
//        压机的寄存器读写走 IServoPressTransport（压机专用读写子集，
//        不再向上暴露 IPlcClient 的 PLC 完整语义；物理链路仍是一台 Modbus-RTU 从站），
//        参数段（<see cref="ParametersJson"/>）随实例持有，多工位共压机时共享。
//        放在 Hardware.PLC 工程而非 Hardware 工程：本接口需要引用通讯抽象，
//        而依赖方向是 Hardware.PLC → Hardware（反向不可行）。
// ============================================================================

using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.PLC.ServoPress;

/// <summary>
/// 伺服压机设备接口。压机 = 一台 Modbus 从站 + 一份设备参数，
/// 上层（模块上下文/调试页）通过 <see cref="Transport"/> 做寄存器读写，
/// 通过 <see cref="ParametersJson"/> 取设备级参数。
/// </summary>
public interface IServoPressDevice : IHardwareDevice
{
    /// <summary>压机通讯传输（伺服专机即一台 Modbus-RTU 从站；连接状态由本设备转译）</summary>
    IServoPressTransport Transport { get; }

    /// <summary>
    /// 设备参数负载（序列化后的模块参数段，由模块编解码，硬件层只搬运不解释）。
    /// 空串表示尚未配置，消费方回退到工位段内的旧参数。
    /// </summary>
    string ParametersJson { get; set; }
}
