using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Keyence.Models;
using AppFramework.Hardware.PLC.Keyence.Plugins;
using HslCommunication;
using HslCommunication.Profinet.Keyence;

namespace AppFramework.Hardware.PLC.Keyence;

/// <summary>基恩士 MC 协议 PLC 客户端（QnA 兼容 3E 帧，TCP；DM 整字读写）。</summary>
/// <remarks>字符串访问仅经 <see cref="IPlcStringReader"/>；泛型 <c>ReadAsync&lt;string&gt;</c>
/// 与 <c>WriteAsync&lt;string&gt;</c> 抛 <see cref="NotSupportedException"/>。</remarks>
public sealed class KeyenceMcPlcClient : HardwareDeviceBase, IPlcClient, IPlcStringReader
{
    /// <summary>
    /// 离线时链路探测节流窗口(ms)：窗口内重复读写直接抛 <see cref="PlcNotConnectedException"/>，
    /// 设备恢复后最多一个窗口期即由读写路径自愈恢复。
    /// </summary>
    private const int OfflineProbeCooldownMs = 1000;

    /// <summary>固定握手数据块宽度(DM 字)：单次字符串读取不得跨出该块，避免读到块外无关数据。</summary>
    private const int MaxStringWordCount = 32;

    /// <summary>硬件共享心跳轮询周期(ms)：PLC 约 500ms 发起一次心跳，100ms 轮询可及时应答。</summary>
    private const int SharedHeartbeatPollIntervalMs = 100;

    /// <summary>硬件共享心跳超时(ms)：超过窗口未检测到 DM3000 状态变化并按值镜像到 DM3002 即告警。</summary>
    private const int SharedHeartbeatTimeoutMs = 3000;

    private readonly KeyenceMcPlcOptions _options;
    private readonly KeyenceMcNet _client;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>设备级通讯地址（固定心跳读/写槽；构造期一次建好，之后只读）</summary>
    private readonly IHardwareAddressProvider _heartbeatAddresses;

    /// <summary>硬件共享心跳生命周期保护：同一 PLC 实例只启动一条后台应答循环。</summary>
    private readonly object _sharedHeartbeatSync = new();
    private CancellationTokenSource? _sharedHeartbeatCts;
    private bool _sharedHeartbeatFaultLogged;

    /// <summary>上次离线连接探测时刻（尽力节流提示，并发读写线程访问无需严格同步）</summary>
    private DateTime _lastOfflineProbeUtc = DateTime.MinValue;

    /// <param name="options">连接配置</param>
    public KeyenceMcPlcClient(KeyenceMcPlcOptions options)
        : base((options ?? throw new ArgumentNullException(nameof(options))).Name,
               HardwareDeviceTypes.KeyenceMc,
               KeyenceMcPlcPlugin.Instance.DisplayNameKey,
               HardwareCategory.Plc)
    {
        _options = options;

        // HSL 13.x 双模式客户端在读写时内部自动建连，读写结果即链路真相
        _client = new KeyenceMcNet(options.IpAddress, options.Port)
        {
            ConnectTimeOut = options.ConnectTimeoutMs,
            ReceiveTimeOut = options.ReceiveTimeoutMs
        };
        List<HardwareAddressPoint> heartbeatPoints =
        [
            new HardwareAddressPoint(HardwareLogicalAddress.HeartbeatRead, options.HeartbeatAddress,
                AddressAccess.Read, AddressKind.Int16, "ADDR_HeartbeatRead")
        ];
        if (!string.IsNullOrWhiteSpace(options.HeartbeatWriteAddress))
        {
            heartbeatPoints.Add(new HardwareAddressPoint(HardwareLogicalAddress.HeartbeatWrite,
                options.HeartbeatWriteAddress, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_HeartbeatWrite"));
        }
        _heartbeatAddresses = new HardwareAddressProvider(heartbeatPoints);
    }

    /// <inheritdoc />
    public override IHardwareAddressProvider? CommAddresses => _heartbeatAddresses;

    /// <inheritdoc />
    public bool IsConnected => State == HardwareConnectionState.Connected;

    #region 连接管理

    /// <summary>连接核心逻辑：一次心跳地址读验证链路（状态由基类模板维护）</summary>
    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                OperateResult<ushort> probe = _client.ReadUInt16(_options.HeartbeatAddress);
                if (!probe.IsSuccess)
                {
                    throw new InvalidOperationException(probe.Message);
                }
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
        EnsureSharedHeartbeatStarted();
        return true;
    }

    /// <summary>断开核心逻辑：关闭连接（幂等）</summary>
    protected override async Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                try
                {
                    _client.ConnectClose();
                }
                catch
                {
                    // 关闭异常忽略
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>心跳探测：读一次心跳地址成功即存活（经信号量排队，不与业务读写死锁）</summary>
    protected override Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
        => ProbeHeartbeatAsync(ReadHeartbeatOnceAsync, null, _options.HeartbeatAddress, null, cancellationToken);

    /// <summary>读一次心跳地址判成功（经信号量互斥）</summary>
    private async Task<bool> ReadHeartbeatOnceAsync(string address, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => _client.ReadUInt16(address).IsSuccess, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    #endregion

    #region 泛型读写

    /// <inheritdoc />
    public async Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
    {
        var type = typeof(T);
        if (type == typeof(bool))
        {
            return (T)(object)await ExecuteReadAsync(() => _client.ReadBool(address), cancellationToken).ConfigureAwait(false);
        }
        if (type == typeof(short))
        {
            return (T)(object)await ExecuteReadAsync(() => _client.ReadInt16(address), cancellationToken).ConfigureAwait(false);
        }
        if (type == typeof(ushort))
        {
            return (T)(object)await ExecuteReadAsync(() => _client.ReadUInt16(address), cancellationToken).ConfigureAwait(false);
        }
        if (type == typeof(int))
        {
            return (T)(object)await ExecuteReadAsync(() => _client.ReadInt32(address), cancellationToken).ConfigureAwait(false);
        }
        if (type == typeof(float))
        {
            return (T)(object)await ExecuteReadAsync(() => _client.ReadFloat(address), cancellationToken).ConfigureAwait(false);
        }
        if (type == typeof(double))
        {
            return (T)(object)await ExecuteReadAsync(() => _client.ReadDouble(address), cancellationToken).ConfigureAwait(false);
        }

        throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);
    }

    /// <inheritdoc />
    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
    {
        var type = typeof(T);
        if (type == typeof(bool))
        {
            return ExecuteWriteAsync(() => _client.Write(address, (bool)(object)value!), cancellationToken);
        }
        if (type == typeof(short))
        {
            return ExecuteWriteAsync(() => _client.Write(address, (short)(object)value!), cancellationToken);
        }
        if (type == typeof(ushort))
        {
            return ExecuteWriteAsync(() => _client.Write(address, (ushort)(object)value!), cancellationToken);
        }
        if (type == typeof(int))
        {
            return ExecuteWriteAsync(() => _client.Write(address, (int)(object)value!), cancellationToken);
        }
        if (type == typeof(float))
        {
            return ExecuteWriteAsync(() => _client.Write(address, (float)(object)value!), cancellationToken);
        }
        if (type == typeof(double))
        {
            return ExecuteWriteAsync(() => _client.Write(address, (double)(object)value!), cancellationToken);
        }

        throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);
    }

    #endregion

    #region 定长字符串读取

    /// <inheritdoc />
    public async Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default)
    {
        // 少于 1 字符按 1 字符读取：方法自身保持健壮，正常裁剪由调用方（模块）负责
        int charCount = Math.Max(1, length);

        // 字符数 → 字数：19 字符占 10 个 DM 字（long 中转避免 length 接近 int.MaxValue 时溢出）
        int words = (int)(((long)charCount + 1) / 2);
        if (words > MaxStringWordCount)
        {
            // 显式拒绝超长读取，不静默截断（截断会让调用方拿到不完整字符串）
            throw new ArgumentOutOfRangeException(nameof(length), length,
                $"Requested string read needs {words} words, which exceeds the fixed {MaxStringWordCount}-word handshake block limit.");
        }

        string raw = await ExecuteReadAsync(
            () => _client.ReadString(address, (ushort)words), cancellationToken).ConfigureAwait(false);
        return FixStringWordOrder(raw);
    }

    /// <summary>
    /// 基恩士 DM 字内字符串按高字节在前存储，而 HSL 的 ReadString 按低字节在前解码，
    /// 导致每个字的两个字符顺序颠倒（123456 读成 214365）；此处按字内字符成对还原。
    /// </summary>
    internal static string FixStringWordOrder(string raw)
    {
        if (raw.Length < 2)
        {
            return raw;
        }

        char[] chars = raw.ToCharArray();
        for (int i = 0; i + 1 < chars.Length; i += 2)
        {
            (chars[i], chars[i + 1]) = (chars[i + 1], chars[i]);
        }
        return new string(chars);
    }

    #endregion

    #region 位读写

    /// <inheritdoc />
    public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
    {
        if (count < 1 || count > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        return ExecuteReadAsync(() => _client.ReadBool(address, (ushort)count), cancellationToken);
    }

    /// <inheritdoc />
    public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
    {
        return ExecuteWriteAsync(() => _client.Write(address, value), cancellationToken);
    }

    #endregion

    #region 批量离散读取

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, object>> ReadManyAsync(
        IEnumerable<string> addresses, CancellationToken cancellationToken = default)
    {
        var results = new Dictionary<string, object>();
        foreach (string address in addresses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // DM 字按 16 位无符号读取；失败的地址跳过（不中断）
                results[address] = await ExecuteReadAsync(() => _client.ReadUInt16(address), cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // 读取失败的地址不包含在结果中
            }
        }
        return results;
    }

    #endregion

    #region 手动操作语义方法（基恩士模块不使用，按接口契约抛不支持）

    /// <inheritdoc />
    public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);

    /// <inheritdoc />
    public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);

    /// <inheritdoc />
    public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);

    /// <inheritdoc />
    public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);

    /// <inheritdoc />
    public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);

    /// <inheritdoc />
    public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);

    /// <inheritdoc />
    public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(LanguageManager.Instance["EXC_PlcOperationNotSupported"]);

    #endregion

    #region 内部实现

    /// <summary>
    /// 链路前置检查：已连接直接放行；未连接时按节流窗口以一次心跳地址读探测链路
    /// （HSL 库内自动重连），窗口内或探测失败即时抛 <see cref="PlcNotConnectedException"/>。
    /// </summary>
    private async Task EnsureLinkReadyAsync(CancellationToken cancellationToken)
    {
        if (IsConnected)
        {
            return;
        }

        // 锁外快速路径：冷却窗口（自上次探测失败结束时刻起算）内直接抛离线异常
        if ((DateTime.UtcNow - _lastOfflineProbeUtc).TotalMilliseconds < OfflineProbeCooldownMs)
        {
            throw new PlcNotConnectedException(Name);
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 锁内复查：等锁期间重连服务可能已建立连接
            if (IsConnected)
            {
                return;
            }

            // 二次节流检查：排队期间另一线程刚探测失败的，直接快速失败
            if ((DateTime.UtcNow - _lastOfflineProbeUtc).TotalMilliseconds < OfflineProbeCooldownMs)
            {
                throw new PlcNotConnectedException(Name);
            }

            OperateResult<ushort> probe = await Task.Run(
                () => _client.ReadUInt16(_options.HeartbeatAddress), cancellationToken).ConfigureAwait(false);
            if (!probe.IsSuccess)
            {
                _lastOfflineProbeUtc = DateTime.UtcNow;
                throw new PlcNotConnectedException(Name, new InvalidOperationException(probe.Message));
            }
            SetState(HardwareConnectionState.Connected);
        }
        finally
        {
            _lock.Release();
        }
        EnsureSharedHeartbeatStarted();
    }

    /// <summary>执行读取：离线快速失败；失败置 Error 并抛出，恢复由链路闸门/心跳重连闭环。</summary>
    private async Task<T> ExecuteReadAsync<T>(Func<OperateResult<T>> operation, CancellationToken cancellationToken)
    {
        await EnsureLinkReadyAsync(cancellationToken).ConfigureAwait(false);
        T value;
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            value = await Task.Run(() =>
            {
                OperateResult<T> result = operation();
                if (!result.IsSuccess)
                {
                    SetState(HardwareConnectionState.Error);
                    throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_PlcReadFail"], result.ErrorCode, result.Message));
                }

                SetState(HardwareConnectionState.Connected);
                return result.Content;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
        EnsureSharedHeartbeatStarted();
        return value;
    }

    /// <summary>执行写入：离线快速失败；失败置 Error 并抛出，下一次读写由 HSL 库内自动重连自愈。</summary>
    private async Task ExecuteWriteAsync(Func<OperateResult> operation, CancellationToken cancellationToken)
    {
        await EnsureLinkReadyAsync(cancellationToken).ConfigureAwait(false);
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                OperateResult result = operation();
                if (!result.IsSuccess)
                {
                    SetState(HardwareConnectionState.Error);
                    throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_PlcWriteFail"], result.ErrorCode, result.Message));
                }

                SetState(HardwareConnectionState.Connected);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
        EnsureSharedHeartbeatStarted();
    }

    /// <summary>
    /// 启动 PLC 硬件共享心跳：整个 Keyence PLC 实例只保留一条后台循环，供绑定到同一 PLC 的
    /// 内阻/绝缘/电容模块共用（模块不单独维护内部心跳）。PLC 在 DM3000 写 1/0 发起心跳，
    /// 本机在 DM3002 同步写 1/0 应答。DM3008 为 PLC 内部流程地址，本机不访问。
    /// </summary>
    private void EnsureSharedHeartbeatStarted()
    {
        if (string.IsNullOrWhiteSpace(_options.HeartbeatAddress)
            || string.IsNullOrWhiteSpace(_options.HeartbeatWriteAddress))
        {
            return;
        }

        lock (_sharedHeartbeatSync)
        {
            if (_sharedHeartbeatCts is not null)
            {
                return;
            }
            CancellationTokenSource cts = new();
            _sharedHeartbeatCts = cts;
            PlcChangeReplyHeartbeatChannel channel = new(
                _options.HeartbeatAddress,
                _options.HeartbeatWriteAddress,
                SharedHeartbeatPollIntervalMs,
                SharedHeartbeatTimeoutMs);
            _ = Task.Run(() => RunSharedHeartbeatAsync(channel, cts.Token));
        }
    }

    private async Task RunSharedHeartbeatAsync(PlcChangeReplyHeartbeatChannel channel, CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(SharedHeartbeatPollIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!IsConnected)
                {
                    continue;
                }
                try
                {
                    await channel.PollAsync(
                        ReadSharedHeartbeatWordAsync,
                        WriteSharedHeartbeatWordAsync,
                        DateTimeOffset.UtcNow,
                        cancellationToken).ConfigureAwait(false);
                    if (channel.IsTimedOut)
                    {
                        ReportSharedHeartbeatFault(
                            $"PLC 共享心跳超时：未检测到 PLC 在 {_options.HeartbeatAddress} 的状态变化，或应答写入 {_options.HeartbeatWriteAddress} 失败");
                    }
                    else
                    {
                        ClearSharedHeartbeatFault("PLC 共享心跳恢复正常");
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ReportSharedHeartbeatFault($"PLC 共享心跳读写失败：{ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 释放时取消
        }
    }

    private async Task<ushort> ReadSharedHeartbeatWordAsync(string address, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                OperateResult<ushort> result = _client.ReadUInt16(address);
                if (!result.IsSuccess)
                {
                    SetState(HardwareConnectionState.Error);
                    throw new InvalidOperationException(
                        string.Format(LanguageManager.Instance["EXC_PlcReadFail"], result.ErrorCode, result.Message));
                }
                return result.Content;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task WriteSharedHeartbeatWordAsync(string address, ushort value, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                OperateResult result = _client.Write(address, value);
                if (!result.IsSuccess)
                {
                    SetState(HardwareConnectionState.Error);
                    throw new InvalidOperationException(
                        string.Format(LanguageManager.Instance["EXC_PlcWriteFail"], result.ErrorCode, result.Message));
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void ReportSharedHeartbeatFault(string message)
    {
        if (_sharedHeartbeatFaultLogged)
        {
            return;
        }
        _sharedHeartbeatFaultLogged = true;
        AppendLog(HardwareLogLevel.Warn, message);
    }

    private void ClearSharedHeartbeatFault(string message)
    {
        if (!_sharedHeartbeatFaultLogged)
        {
            return;
        }
        _sharedHeartbeatFaultLogged = false;
        AppendLog(HardwareLogLevel.Info, message);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancellationTokenSource? cts;
            lock (_sharedHeartbeatSync)
            {
                cts = _sharedHeartbeatCts;
                _sharedHeartbeatCts = null;
            }
            try
            {
                cts?.Cancel();
            }
            catch
            {
                // 释放时忽略异常
            }
            cts?.Dispose();
            try
            {
                _client.ConnectClose();
            }
            catch
            {
                // 释放时忽略异常
            }
            _lock.Dispose();
        }
        base.Dispose(disposing);
    }

    #endregion
}
