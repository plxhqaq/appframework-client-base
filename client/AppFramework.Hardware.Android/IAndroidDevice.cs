using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android;

/// <summary>
/// ADB 命令的节拍语义。间隔从上一条件命令收到反馈后开始计算，
/// 实际间隔取设备统一最小间隔、本条语义间隔与上一条语义间隔的最大值。
/// </summary>
public enum AndroidCommandKind
{
    /// <summary>读取语义，默认最小间隔 500ms。</summary>
    Read,

    /// <summary>写入语义，默认最小间隔 800ms。</summary>
    Write,

    /// <summary>特殊命令语义，默认最小间隔 1000ms。</summary>
    Special
}

/// <summary>可通过主机 ADB 客户端访问的 Android 设备。</summary>
public interface IAndroidDevice : IHardwareDevice
{
    /// <summary>配置中显式指定的 ADB 序列号。</summary>
    string SerialNumber { get; }

    /// <summary>
    /// 执行完整 ADB 参数载荷。实现必须自动添加 <c>-s SerialNumber</c>，
    /// 并串行执行所有设备命令；命令拼装由调用方负责。
    /// </summary>
    /// <param name="arguments">追加到 <c>adb -s SerialNumber</c> 后的完整参数。</param>
    /// <param name="kind">命令节拍语义。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    /// <returns>ADB 进程的标准输出原样文本。</returns>
    Task<string> ExecuteAdbAsync(
        IReadOnlyList<string> arguments,
        AndroidCommandKind kind,
        CancellationToken cancellationToken = default);
}
