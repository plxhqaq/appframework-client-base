using System.Collections.Concurrent;

namespace AppFramework.Hardware.Android;

/// <summary>
/// 单个 Android 板卡的主板操作闸。测试、设备调试和通用 ADB 命令共用同一实例，
/// 只允许零等待抢闸；忙时由调用方立即拒绝，避免跨页面排队或重叠执行。
/// </summary>
public sealed class AndroidBoardCommandGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsBusy => _gate.CurrentCount == 0;

    public bool TryEnter() => _gate.Wait(0);

    public void Release() => _gate.Release();
}

/// <summary>
/// 按设备标识（类别 + 名称）提供共享主板操作闸。由组合根注册为单例，通用设备页与
/// RightWiper 工位解析同一设备时取得同一闸；热重载重建同名称实例后仍复用原闸，
/// 避免测试/调试在新旧实例交替窗口内重叠执行。未注册协调器时通用设备页不受影响。
/// </summary>
public sealed class AndroidBoardCommandCoordinator
{
    private readonly ConcurrentDictionary<string, AndroidBoardCommandGate> _gates =
        new(StringComparer.OrdinalIgnoreCase);

    public AndroidBoardCommandGate GetGate(IAndroidDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        string key = $"{device.Category}:{device.Name}";
        return _gates.GetOrAdd(key, static _ => new AndroidBoardCommandGate());
    }
}
