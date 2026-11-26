using System.Collections.Concurrent;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Manager;

/// <summary>
/// 统一硬件注册表实现（<see cref="ConcurrentDictionary{TKey,TValue}"/>，键为 类别:名称）。
/// 事件在集合操作完成后（锁外）触发。线程安全。
/// <para>
/// G5-2（C1）：本注册表是全部硬件实例的<b>唯一事实源与唯一释放所有者</b>。实例由引导服务
/// 仅注册到此处（类别管理器降级为其上的只读视图，不再自持、不再释放）。<see cref="Dispose"/>
/// 由 DI 容器在关闭时调用，按<b>注册逆序</b>对每台设备「先断开再释放」（与装配方向相反，
/// 消费者先于依赖退役）。进程退出的真实断连时序属硬件在环，须真机回归覆盖。
/// </para>
/// </summary>
public sealed class HardwareRegistry : IHardwareRegistry, IDisposable
{
    private readonly ConcurrentDictionary<string, IHardwareDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _registrationOrder = [];   // 注册顺序（键），释放按此逆序
    private readonly Lock _orderGate = new();
    private bool _disposed;

    /// <inheritdoc />
    public event EventHandler<IHardwareDevice>? DeviceAdded;

    /// <inheritdoc />
    public event EventHandler<IHardwareDevice>? DeviceRemoved;

    /// <inheritdoc />
    public IReadOnlyList<IHardwareDevice> Devices => [.. _devices.Values];

    /// <inheritdoc />
    public void Register(IHardwareDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        ObjectDisposedException.ThrowIf(_disposed, this);

        string key = BuildKey(device.Category, device.Name);
        if (!_devices.TryAdd(key, device))
        {
            throw new InvalidOperationException($"硬件 {device.Category}:{device.Name} 已注册");
        }
        lock (_orderGate)
        {
            _registrationOrder.Add(key);
        }
        DeviceAdded?.Invoke(this, device);
    }

    /// <inheritdoc />
    public bool Unregister(HardwareCategory category, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        string key = BuildKey(category, name);
        if (!_devices.TryRemove(key, out IHardwareDevice? removed))
        {
            return false;
        }
        lock (_orderGate)
        {
            _registrationOrder.Remove(key);
        }
        DeviceRemoved?.Invoke(this, removed);
        return true;
    }

    /// <inheritdoc />
    public IHardwareDevice? Get(HardwareCategory category, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _devices.TryGetValue(BuildKey(category, name), out IHardwareDevice? device) ? device : null;
    }

    private static string BuildKey(HardwareCategory category, string name) => $"{category}:{name}";

    /// <summary>
    /// 释放全部设备：按注册逆序「先断开（仅已连接/连接中）再释放」，逐台容错继续。幂等。
    /// 释放后 <see cref="Register"/> 抛 <see cref="ObjectDisposedException"/>。
    /// </summary>
    public void Dispose()
    {
        string[] reverse;
        lock (_orderGate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            reverse = [.. _registrationOrder];
            Array.Reverse(reverse);
            _registrationOrder.Clear();
        }

        foreach (string key in reverse)
        {
            if (_devices.TryRemove(key, out IHardwareDevice? device))
            {
                ReleaseDevice(device);
            }
        }
    }

    /// <summary>断开（若已连接/连接中）后释放单台设备；任一步失败都不中断其余设备释放。</summary>
    private static void ReleaseDevice(IHardwareDevice device)
    {
        try
        {
            if (device.State is HardwareConnectionState.Connected or HardwareConnectionState.Connecting)
            {
                device.DisconnectAsync().GetAwaiter().GetResult();
            }
        }
        catch
        {
            // 断开失败仍继续释放
        }

        try
        {
            device.Dispose();
        }
        catch
        {
            // 释放失败继续下一台
        }
    }
}
