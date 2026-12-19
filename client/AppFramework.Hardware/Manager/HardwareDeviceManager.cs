using System.Collections.Concurrent;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Manager;

/// <summary>
/// 设备管理器泛型基类（G5-1：合并 4 套同构设备管理器的公共管道）。
/// 承载 <see cref="ConcurrentDictionary{TKey,TValue}"/>（键为实例名，OrdinalIgnoreCase）之上的
/// Register / Unregister / Get / GetOrDefault / GetAll / ConnectAll / DisconnectAll / Dispose 全套同构操作，
/// 具体管理器（PLC / 采集器 / 控制卡）仅保留类型特有部分（接口方法名、异常文案、连接判据、释放前是否先断开）。
/// <para>
/// 本基类刻意不依赖 <c>AppFramework.Core</c>（不引用 <c>LanguageManager</c>）：重复注册 / 未找到两处异常
/// 通过异常工厂委托由派生类传入，保持 Hardware 抽象层与上层解耦。线程安全（承 ConcurrentDictionary 语义）。
/// </para>
/// </summary>
/// <typeparam name="TDevice">设备类型（须实现 <see cref="IHardwareDevice"/>）</typeparam>
public abstract class HardwareDeviceManager<TDevice> where TDevice : class, IHardwareDevice
{
    private readonly ConcurrentDictionary<string, TDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <summary>底层实时字典（供 <see cref="GetAll"/> 直接返回，保持改造前"返回实时视图"的语义）。</summary>
    protected IReadOnlyDictionary<string, TDevice> Devices => _devices;

    /// <summary>管理器是否已释放（派生类如需自定义释放判据可读）。</summary>
    protected bool IsDisposed => _disposed;

    /// <summary>
    /// 连接判据：仅自启动（AutoStart）且"未连接 / 错误"态才发起连接（采集器 / PLC 采用）。
    /// 控制卡覆盖为"非已连接"（<c>State != Connected</c>），与改造前逐类行为一致。
    /// </summary>
    protected virtual bool ShouldConnect(TDevice device)
        => device.AutoStart && device.State is HardwareConnectionState.Disconnected or HardwareConnectionState.Error;

    /// <summary>
    /// 断开判据：默认"已连接 / 正在连接"才发起断开（采集器 / PLC 采用）。
    /// 控制卡覆盖为仅"已连接"（<c>State == Connected</c>），与改造前逐类行为一致。
    /// </summary>
    protected virtual bool ShouldDisconnect(TDevice device)
        => device.State is HardwareConnectionState.Connected or HardwareConnectionState.Connecting;

    /// <summary>已释放时抛 <see cref="ObjectDisposedException"/>（供派生类守卫自定义成员）。</summary>
    protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>
    /// 注册设备。名称重复时以 <paramref name="duplicateFactory"/> 构造的异常抛出
    /// （异常文案含本地化，由派生类传入以保持基类不依赖 Core/LanguageManager）。
    /// </summary>
    protected void Register(TDevice device, Func<TDevice, Exception> duplicateFactory)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(device);

        if (!_devices.TryAdd(device.Name, device))
        {
            throw duplicateFactory(device);
        }
    }

    /// <summary>
    /// 移除指定设备：已连接/正在连接时先同步断开，再移除。幂等（不存在返回 false）。
    /// 断开失败不阻断移除流程（设备实例的 Dispose 由调用方负责）。
    /// </summary>
    protected bool Unregister(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_devices.TryRemove(name, out TDevice? device))
        {
            return false;
        }

        try
        {
            if (ShouldDisconnect(device))
            {
                device.DisconnectAsync().GetAwaiter().GetResult();
            }
        }
        catch
        {
            // 断开失败不阻断移除流程（设备实例的 Dispose 由调用方负责）
        }

        return true;
    }

    /// <summary>按名称获取设备，不存在时返回 null。</summary>
    protected TDevice? GetOrDefault(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _devices.TryGetValue(name, out TDevice? device) ? device : null;
    }

    /// <summary>按名称获取设备，不存在时以 <paramref name="notFoundFactory"/> 构造的异常抛出。</summary>
    protected TDevice Get(string name, Func<string, Exception> notFoundFactory)
    {
        return GetOrDefault(name) ?? throw notFoundFactory(name);
    }

    /// <summary>获取所有已注册设备（实时字典视图，与改造前 GetAll 语义一致）。</summary>
    protected IReadOnlyDictionary<string, TDevice> GetAll()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _devices;
    }

    /// <summary>获取所有已注册设备的只读快照（采集器 <c>Collectors</c> 属性用，返回新数组）。</summary>
    protected IReadOnlyList<TDevice> Snapshot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return [.. _devices.Values];
    }

    /// <summary>连接全部满足 <see cref="ShouldConnect"/> 的设备。单个失败继续下一个，不中断整体流程。</summary>
    protected async Task ConnectAllAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        foreach (TDevice device in _devices.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ShouldConnect(device))
            {
                try
                {
                    await device.ConnectAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // 连接失败时继续处理下一个，不中断整体流程（失败已记录到设备日志）
                }
            }
        }
    }

    /// <summary>断开全部满足 <see cref="ShouldDisconnect"/> 的设备。单个失败继续下一个，不中断整体流程。</summary>
    protected async Task DisconnectAllAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        foreach (TDevice device in _devices.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ShouldDisconnect(device))
            {
                try
                {
                    await device.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // 断开失败时继续处理下一个，不中断整体流程
                }
            }
        }
    }

    /// <summary>
    /// 释放：逐个处置设备后清空集合。幂等。<paramref name="disconnectBeforeDispose"/> 为 true 时，
    /// 已连接设备先同步断开再 Dispose（采集器采用）；为 false 时仅 Dispose（PLC / 控制卡采用）。
    /// </summary>
    protected void DisposeAll(bool disconnectBeforeDispose)
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        foreach (TDevice device in _devices.Values)
        {
            try
            {
                if (disconnectBeforeDispose && ShouldDisconnect(device))
                {
                    device.DisconnectAsync().GetAwaiter().GetResult();
                }
                device.Dispose();
            }
            catch
            {
                // 释放失败时继续处理下一个
            }
        }

        _devices.Clear();
    }
}
