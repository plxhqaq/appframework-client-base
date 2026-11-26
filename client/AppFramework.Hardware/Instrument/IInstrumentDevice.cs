// ============================================================================
//  文件：IInstrumentDevice.cs
//  说明：仪器设备接口（通用仪表/测试仪器的「命令-响应」交互面）。
//        在通用硬件接口（IHardwareDevice）之上补充：发送命令、查询响应、
//        订阅设备主动返回的数据帧（如 TH9110 绝缘耐压测试仪「自动返回测试结果」）。
//        WPF-free；模块与设备功能窗口只依赖本抽象，不感知具体传输实现
//        （串口 / 串口转网口透传等在插件工程内落地）。
// ============================================================================

using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Instrument;

/// <summary>
/// 仪器设备接口。在 <see cref="IHardwareDevice"/> 通用生命周期之上，
/// 提供仪器特有的命令交互能力（查询/下发/主动帧订阅）。
/// </summary>
public interface IInstrumentDevice : IHardwareDevice
{
    /// <summary>
    /// 发送命令并等待一条响应（按设备分帧规则读取，自动过滤命令回显）。
    /// 未连接或响应超时抛异常（<see cref="InvalidOperationException"/> / <see cref="TimeoutException"/>），
    /// 由调用方（模块状态机/调试页）决定降级或提示。
    /// </summary>
    /// <param name="command">命令文本（不含结束符；结束符由传输层按设备约定追加）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>设备响应帧文本（已去除结束符与空白规范化）</returns>
    Task<string> QueryAsync(string command, CancellationToken cancellationToken = default);

    /// <summary>
    /// 发送命令不等待响应（如触发测试等无回显命令）。
    /// 未连接时抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    /// <param name="command">命令文本（不含结束符）</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task SendAsync(string command, CancellationToken cancellationToken = default);

    /// <summary>
    /// 收到设备<b>主动返回</b>的数据帧时触发（非查询响应，如测试结束自动返回的结果帧）。
    /// 可能在任意线程触发，订阅方需自行切换线程。
    /// </summary>
    event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;
}
