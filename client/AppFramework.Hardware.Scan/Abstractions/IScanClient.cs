
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Scan.Abstractions
{
    /// <summary>
    /// 通用扫码枪客户端接口（基于统一硬件抽象 <see cref="IHardwareDevice"/>）。
    /// 名称/状态/连接时间/自启动/配置快照/内存日志与连接/断开能力由其提供；
    /// 条码以接收事件为主，另支持向枪下发触发/指令字符串（仅支持自动扫码的枪有效）。
    /// </summary>
    public interface IScanClient : IHardwareDevice
    {
        /// <summary>
        /// 收到扫码数据（条码已清洗：去除回车换行与空白、过滤 NoRead 空码）。
        /// 可能在 IO 线程触发，消费方自行切换线程。
        /// </summary>
        event EventHandler<ScanDataReceivedEventArgs>? DataReceived;

        /// <summary>
        /// 本实例是否支持自动扫码（USB 键盘仿真枪为 false，对其下发指令无效）。
        /// </summary>
        bool SupportsAutoScan { get; }

        /// <summary>
        /// 向扫码枪发送指令字符串（如触发扫码）；未连接时静默忽略，
        /// 发送异常仅记内存日志不抛出。
        /// </summary>
        /// <param name="command">指令文本</param>
        void SendCommand(string command);
    }
}
