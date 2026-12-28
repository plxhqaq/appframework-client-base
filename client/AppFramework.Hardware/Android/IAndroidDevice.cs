using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android;

/// <summary>可通过主机 ADB 客户端访问的 Android 设备。</summary>
public interface IAndroidDevice : IHardwareDevice
{
    /// <summary>配置中显式指定的 ADB 序列号。</summary>
    string SerialNumber { get; }

    /// <summary>单条 ADB 指令的外层看门狗上限（Android 设备硬件设置可调）。</summary>
    TimeSpan CommandWatchdog => TimeSpan.FromSeconds(60);

    /// <summary>相邻两条 ADB 指令的最小间隔（Android 设备硬件设置可调；从上一条反馈返回起算）。</summary>
    TimeSpan CommandInterval => TimeSpan.Zero;

    /// <summary>
    /// 执行完整 ADB 参数载荷。实现必须自动添加 <c>-s SerialNumber</c>，
    /// 并串行执行所有设备命令；命令拼装由调用方负责。
    /// </summary>
    /// <param name="arguments">追加到 <c>adb -s SerialNumber</c> 后的完整参数。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    /// <returns>ADB 进程的标准输出原样文本。</returns>
    Task<string> ExecuteAdbAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default);
}
