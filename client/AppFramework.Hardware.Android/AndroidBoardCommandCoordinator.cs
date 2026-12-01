using System.Runtime.CompilerServices;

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
/// 按 Android 设备实例提供共享主板操作闸。由组合根注册为单例，通用设备页与
/// RightWiper 工位解析同一设备时取得同一闸；未注册协调器时通用设备页不受影响。
/// </summary>
public sealed class AndroidBoardCommandCoordinator
{
    private readonly ConditionalWeakTable<IAndroidDevice, AndroidBoardCommandGate> _gates = new();

    public AndroidBoardCommandGate GetGate(IAndroidDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return _gates.GetValue(device, static _ => new AndroidBoardCommandGate());
    }
}
