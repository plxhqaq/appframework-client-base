// ============================================================================
//  文件：ModbusTcpPlcClient.cs
//  说明：Modbus-TCP PLC 通讯客户端（基于 HslCommunication 13.0.0 实现，
//        对齐官方“双模式客户端”用法：不再手工 ConnectServer 建连，
//        读写操作的结果即链路真相——链路断开后 HSL 客户端会在下一次
//        读写时库内自动重连，连不上仅返回 IsSuccess=false，不抛异常）。
//        基于统一硬件抽象（HardwareDeviceBase）：连接/断开/状态/日志由其提供。
//        - 线程安全：所有读写操作经 SemaphoreSlim(1,1) 互斥（HSL 客户端单连接）。
//        - 断线处理：读写失败统一置 Error 状态并抛异常，恢复由链路闸门与
//          统一心跳/重连服务承接（离线时即时失败节流，避免逐次进入秒级超时）。
//        - 同步 HSL API 通过 Task.Run 包装为异步。
//        HSL 授权需在应用启动时全局设置（HslCommunication.Authorization.
//        SetAuthorizationCode），与主程序 App.xaml.cs 中的做法一致。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Modbus.Models;
using AppFramework.Hardware.PLC.Modbus.Plugins;
using HslCommunication;
using HslCommunication.ModBus;

namespace AppFramework.Hardware.PLC.Modbus;

/// <summary>
/// Modbus-TCP PLC 通讯客户端。
/// 地址格式为 HSL Modbus 风格的数字字符串（如 "100"、"D200"），由 HSL 解析。
/// </summary>
public sealed class ModbusTcpPlcClient : HardwareDeviceBase, IPlcClient, IPlcStringReader
{
    /// <summary>JOG 启动时写入速度后等待方向位的延时（对齐旧程序 Thread.Sleep(100)）</summary>
    private const int JogStartDelayMs = 100;

    /// <summary>报警复位脉冲宽度（对齐旧程序 Thread.Sleep(100)）</summary>
    private const int AlarmResetPulseMs = 100;

    /// <summary>
    /// 离线时链路探测节流窗口(ms)：窗口内重复读写直接抛 <see cref="PlcNotConnectedException"/>
    /// 不再调 HSL 读写探活，使状态机轮询/事件打断/序列号覆盖在设备离线时即时完成，
    /// 不被秒级超时拖慢；设备恢复后最多一个窗口期即由读写路径自愈恢复。
    /// </summary>
    private const int OfflineProbeCooldownMs = 1000;

    private readonly ModbusTcpPlcOptions _options;
    private readonly ModbusTcpNet _client;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>设备级通讯地址（固定预留心跳读/写槽；构造期一次建好，之后只读）</summary>
    private readonly IHardwareAddressProvider _heartbeatAddresses;

    /// <summary>双向心跳写值计数器（递增作喂狗令牌，避免写坏寄存器）</summary>
    private int _hbCounter;

    /// <summary>上次离线连接探测时刻（尽力节流提示，并发读写线程访问无需严格同步）</summary>
    private DateTime _lastOfflineProbeUtc = DateTime.MinValue;

    /// <param name="options">连接配置</param>
    public ModbusTcpPlcClient(ModbusTcpPlcOptions options)
        : base((options ?? throw new ArgumentNullException(nameof(options))).Name,
               HardwareDeviceTypes.ModbusTcp,
               ModbusTcpPlcPlugin.Instance.DisplayNameKey,
               HardwareCategory.Plc)
    {
        _options = options;
        _client = new ModbusTcpNet(options.IpAddress, options.Port, options.Station)
        {
            ConnectTimeOut = options.ConnectTimeoutMs,
            ReceiveTimeOut = options.ReceiveTimeoutMs,
            IsStringReverse = options.IsStringReverse,
            DataFormat = options.DataFormat
        };
        _heartbeatAddresses = BuildHeartbeatAddresses(options);
    }

    /// <summary>
    /// 构造设备级地址表：始终声明心跳读槽（HeartbeatAddress）；
    /// 配置了 HeartbeatWriteAddress 时追加心跳写槽（双向心跳）。
    /// </summary>
    private static IHardwareAddressProvider BuildHeartbeatAddresses(ModbusTcpPlcOptions options)
    {
        var points = new List<HardwareAddressPoint>(2)
        {
            new(HardwareLogicalAddress.HeartbeatRead, options.HeartbeatAddress,
                AddressAccess.Read, AddressKind.Int16, "ADDR_HeartbeatRead")
        };
        if (!string.IsNullOrEmpty(options.HeartbeatWriteAddress))
        {
            points.Add(new HardwareAddressPoint(HardwareLogicalAddress.HeartbeatWrite, options.HeartbeatWriteAddress!,
                AddressAccess.Write, AddressKind.Int16, "ADDR_HeartbeatWrite"));
        }
        return new HardwareAddressProvider(points);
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
            return await Task.Run(() =>
            {
                // HSL 13.x 双模式客户端在读写时内部自动建连：读成功即“已连上且可通信”，
                // 等价于旧“ConnectServer + 读探活”两步，读写结果就是链路状态来源。
                var probe = _client.Read(_options.HeartbeatAddress, 1);
                if (!probe.IsSuccess)
                {
                    AppendLog(HardwareLogLevel.Error, probe.Message);
                }
                return probe.IsSuccess;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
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

    /// <summary>
    /// 心跳探测：经共享助手 ProbeHeartbeatAsync 读/写固定心跳地址
    /// （读槽 HeartbeatAddress 必选，写槽 HeartbeatWriteAddress 配置后自动双向：
    /// 先递增值喂狗再读回确认）；半开链路下读/写失败即计一次探测失败；
    /// 经信号量排队，不与业务读写互斥死锁。空闲期半开由本探测兼底，
    /// 既有“失败→置 Error→闸门/重连探活恢复”闭环管任务内瞬时抖断，二者互补。
    /// </summary>
    protected override Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
        => ProbeHeartbeatAsync(
            ReadHeartbeatOnceAsync,
            WriteHeartbeatOnceAsync,
            _options.HeartbeatAddress,
            _options.HeartbeatWriteAddress,
            cancellationToken);

    /// <summary>读一次心跳地址判成功（经信号量互斥）</summary>
    private async Task<bool> ReadHeartbeatOnceAsync(string address, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => _client.Read(address, 1).IsSuccess, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>向心跳写地址下发一次递增令牌（经信号量互斥；未配置写地址时不会被调用）</summary>
    private async Task WriteHeartbeatOnceAsync(string address, CancellationToken cancellationToken)
    {
        ushort token = unchecked((ushort)Interlocked.Increment(ref _hbCounter));
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => _client.Write(address, token), cancellationToken).ConfigureAwait(false);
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
            if (PlcAddressFormat.TryParseWordBit(address, out string wordAddress, out int bitIndex))
            {
                ushort word = await ExecuteReadAsync(() => _client.ReadUInt16(wordAddress), cancellationToken).ConfigureAwait(false);
                return (T)(object)PlcBitOperations.GetBit(word, bitIndex);
            }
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
        if (type == typeof(string))
        {
            return (T)(object)await ExecuteReadAsync(() => _client.ReadString(address, _options.StringLength), cancellationToken).ConfigureAwait(false);
        }

        throw new NotSupportedException(string.Format(LanguageManager.Instance["EXC_ModbusReadType"], type.Name));
    }

    /// <summary>
    /// 按字符数读取定长字符串（模块条码区用）。
    /// 通用 <see cref="ReadAsync{T}"/> 的字符串分支按插件配置的固定长度读，
    /// 这里按调用方给的字符数读，避免条码被截断或读进多余字符。
    /// </summary>
    public Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, ushort.MaxValue);
        return ExecuteReadAsync(() => _client.ReadString(address, (ushort)length), cancellationToken);
    }

    /// <inheritdoc />
    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
    {
        var type = typeof(T);
        if (type == typeof(bool))
        {
            if (PlcAddressFormat.TryParseWordBit(address, out string wordAddress, out int bitIndex))
            {
                return WriteWordBitAsync(wordAddress, bitIndex, (bool)(object)value!, cancellationToken);
            }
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
        if (type == typeof(string))
        {
            return ExecuteWriteAsync(() => _client.Write(address, (string)(object)value!, _options.StringLength), cancellationToken);
        }

        throw new NotSupportedException(string.Format(LanguageManager.Instance["EXC_ModbusWriteType"], type.Name));
    }

    #endregion

    #region 位读写

    /// <inheritdoc />
    public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
    {
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        // 批量读取（修正旧程序逐地址读取的缺陷）
        return ExecuteReadAsync(() => _client.ReadBool(address, (ushort)count), cancellationToken);
    }

    /// <inheritdoc />
    public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
    {
        if (PlcAddressFormat.TryParseWordBit(address, out string wordAddress, out int bitIndex))
        {
            return WriteWordBitAsync(wordAddress, bitIndex, value, cancellationToken);
        }
        return ExecuteWriteAsync(() => _client.Write(address, value), cancellationToken);
    }

    /// <summary>Modbus 字内位写：读保持寄存器后仅改目标位再回写，保留同字其余位。</summary>
    private async Task WriteWordBitAsync(string wordAddress, int bitIndex, bool value, CancellationToken cancellationToken)
    {
        ushort word = await ExecuteReadAsync(() => _client.ReadUInt16(wordAddress), cancellationToken).ConfigureAwait(false);
        ushort updated = value ? PlcBitOperations.SetBit(word, bitIndex) : PlcBitOperations.ClearBit(word, bitIndex);
        await ExecuteWriteAsync(() => _client.Write(wordAddress, updated), cancellationToken).ConfigureAwait(false);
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
                // Modbus 保持寄存器按 16 位无符号读取；失败的地址跳过（不中断）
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

    #region 手动操作语义方法

    /// <inheritdoc />
    public async Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
    {
        await WriteAsync(speedAddress, speed, cancellationToken).ConfigureAwait(false);
        await Task.Delay(JogStartDelayMs, cancellationToken).ConfigureAwait(false);
        await WriteAsync(directionAddress, (ushort)1, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
    {
        return WriteAsync(directionAddress, (ushort)0, cancellationToken);
    }

    /// <inheritdoc />
    public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
    {
        return WriteAsync(resetAddress, active ? (ushort)1 : (ushort)0, cancellationToken);
    }

    /// <inheritdoc />
    public async Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
    {
        await WriteAsync(alarmAddress, (ushort)1, cancellationToken).ConfigureAwait(false);
        await Task.Delay(AlarmResetPulseMs, cancellationToken).ConfigureAwait(false);
        await WriteAsync(alarmAddress, (ushort)0, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
    {
        ushort current = await ReadAsync<ushort>(autoSwitchAddress, cancellationToken).ConfigureAwait(false);

        // 对齐旧程序：当前值非 1 视为手动 → 切到自动（1），否则切到手动（0）
        ushort next = current != 1 ? (ushort)1 : (ushort)0;
        await WriteAsync(autoSwitchAddress, next, cancellationToken).ConfigureAwait(false);
        return next;
    }

    /// <inheritdoc />
    public async Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
    {
        ushort current = await ReadAsync<ushort>(shieldingAddress, cancellationToken).ConfigureAwait(false);

        // 对齐旧程序：0 = 启用 → 切到屏蔽（1），否则切到启用（0）
        ushort next = current == 0 ? (ushort)1 : (ushort)0;
        await WriteAsync(shieldingAddress, next, cancellationToken).ConfigureAwait(false);
        return next;
    }

    /// <inheritdoc />
    public async Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
    {
        float position = await ReadAsync<float>(nowPositionAddress, cancellationToken).ConfigureAwait(false);
        await WriteAsync(zeroPointSetAddress, position, cancellationToken).ConfigureAwait(false);
    }

    #endregion

    #region 内部实现

    /// <summary>
    /// 链路前置检查：已连接直接放行；未连接时按节流窗口以一次心跳地址读
    /// 探测链路（HSL 库内会自动重连，成功则继续本次读写，设备恢复在线可由
    /// 读写路径自愈），节流窗口内或探测失败则即时抛出
    /// <see cref="PlcNotConnectedException"/>，取代离线时逐次进入 HSL 读写秒级超时的慢路径。
    /// </summary>
    private async Task EnsureLinkReadyAsync(CancellationToken cancellationToken)
    {
        if (IsConnected)
        {
            return;
        }

        // 锁外快速路径：冷却窗口（自上次探测**失败结束**时刻起算，探测本身耗时 ~1s，
        // 若锚定起点则连续调用每次都跨出窗口退化为逐次探超时）内直接抛离线异常，
        // 不与正在探测的线程排锁
        if ((DateTime.UtcNow - _lastOfflineProbeUtc).TotalMilliseconds < OfflineProbeCooldownMs)
        {
            throw new PlcNotConnectedException(Name);
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 锁内复查：等锁期间重连服务可能已建立连接，避免对刚恢复的链路重复探测
            if (IsConnected)
            {
                return;
            }

            // 二次节流检查：本线程排队期间另一线程刚探测失败的，直接快速失败不再排队探一次
            if ((DateTime.UtcNow - _lastOfflineProbeUtc).TotalMilliseconds < OfflineProbeCooldownMs)
            {
                throw new PlcNotConnectedException(Name);
            }

            // 链路探测 = 读一次心跳地址（库内自动建连/重连，读成功即链路可用）
            var probe = await Task.Run(
                () => _client.Read(_options.HeartbeatAddress, 1), cancellationToken).ConfigureAwait(false);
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
    }

    /// <summary>
    /// 执行读取操作：离线时由前置检查快速失败；已连接下单笔读写失败即视为链路/协议层
    /// 不健康（HSL 客户端内部已把管道标记断开，下一次读写会自动重连），统一置 Error
    /// 状态并抛出异常，恢复交由链路闸门/心跳重连服务闭环。
    /// HSL 同步 API 通过 Task.Run 移出调用线程，SemaphoreSlim 保证单连接互斥。
    /// </summary>
    private async Task<T> ExecuteReadAsync<T>(Func<OperateResult<T>> operation, CancellationToken cancellationToken)
    {
        await EnsureLinkReadyAsync(cancellationToken).ConfigureAwait(false);
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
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
    }

    /// <summary>
    /// 执行写入操作：离线时由前置检查快速失败；已连接下失败同样不再手工重连重试——
    /// 统一置 Error 状态并抛出异常，下一次读写由 HSL 库内自动重连、闸门探活自愈恢复。
    /// </summary>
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
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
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
