using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;

namespace AppFramework.Hardware.PLC.Abstractions
{
    /// <summary>
    /// PLC 读写权限网关（装饰器，模块侧唯一拦截点）。
    /// 内部持有真实 <see cref="IPlcClient"/> 与地址表快照：读方法命中只写/禁读地址、
    /// 写方法命中只读/禁写地址时抛 <see cref="UnauthorizedPlcAccessException"/>，其余原样转发。
    /// 设计约束（性能与实时性红线）：
    /// ① 仅做字典查表 + 转发，不新增 Task.Run/锁/堆分配，轮询下开销远低于单次 RTT；
    /// ② 表外地址默认放行直通（schema 未配置时与旧现场行为等价）；
    /// ③ 权限为模块代码内声明的固定属性，本类不接受任何用户/角色配置输入。
    /// </summary>
    public sealed class PlcAccessGuard : IPlcClient
    {
        private readonly IPlcClient _inner;

        /// <summary>地址表快照（volatile 单次替换，热重绑原子生效，杜绝“新表×旧站号”竞态窗口）</summary>
        private volatile AccessSnapshot? _snapshot;

        /// <param name="inner">被包装的真实 PLC 客户端</param>
        /// <param name="table">初始地址表（null = 直通，直至 <see cref="UpdateAddressTable"/>）</param>
        public PlcAccessGuard(IPlcClient inner, IPlcAddressTable? table = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _snapshot = table is null ? null : AccessSnapshot.Build(table);
        }

        /// <summary>查表结构快照：地址表 + 预编译 Ordinal 权限字典（一次分配、整体替换）</summary>
        private sealed class AccessSnapshot
        {
            public required IPlcAddressTable Table { get; init; }
            public required Dictionary<string, AddressAccess> ByAddress { get; init; }

            public static AccessSnapshot Build(IPlcAddressTable table)
            {
                var byAddress = new Dictionary<string, AddressAccess>(table.Count, StringComparer.Ordinal);
                foreach (HardwareAddressPoint point in table.Points)
                {
                    byAddress[point.Address.PhysicalAddress] = point.Address.Access;
                }

                return new AccessSnapshot { Table = table, ByAddress = byAddress };
            }
        }

        /// <summary>当前生效地址表（未配置时为 null = 全直通）</summary>
        public IPlcAddressTable? AddressTable => _snapshot?.Table;

        /// <summary>原子替换地址表（单次 volatile 写发布新快照；工位号热切换时调用）</summary>
        public void UpdateAddressTable(IPlcAddressTable table)
        {
            ArgumentNullException.ThrowIfNull(table);
            _snapshot = AccessSnapshot.Build(table);
        }

        /// <summary>
        /// 权限检查：表未配置或地址不在表内 → 放行直通；声明权限不含本次操作 → 拒绝。
        /// </summary>
        private void Check(string address, AddressAccess required)
        {
            AccessSnapshot? snapshot = _snapshot;
            if (snapshot is null)
            {
                return;
            }

            if (!snapshot.ByAddress.TryGetValue(address, out AddressAccess allowed))
            {
                return;
            }

            if ((allowed & required) != required)
            {
                string key = required == AddressAccess.Read ? "EXC_PlcReadDenied" : "EXC_PlcWriteDenied";
                throw new UnauthorizedPlcAccessException(string.Format(LanguageManager.Instance[key], address));
            }
        }

        #region IHardwareDevice 直通转发

        /// <inheritdoc />
        public string Name => _inner.Name;

        /// <inheritdoc />
        public string TypeId => _inner.TypeId;

        /// <inheritdoc />
        public string DisplayTypeKey => _inner.DisplayTypeKey;

        /// <inheritdoc />
        public HardwareCategory Category => _inner.Category;

        /// <inheritdoc />
        public HardwareConnectionState State => _inner.State;

        /// <inheritdoc />
        public DateTimeOffset? ConnectedAt => _inner.ConnectedAt;

        /// <inheritdoc />
        public DateTimeOffset? LastDisconnectedAt => _inner.LastDisconnectedAt;

        /// <inheritdoc />
        public bool AutoStart { get => _inner.AutoStart; set => _inner.AutoStart = value; }

        /// <inheritdoc />
        public bool AutoReconnect { get => _inner.AutoReconnect; set => _inner.AutoReconnect = value; }

        /// <inheritdoc />
        public int ReconnectIntervalSeconds { get => _inner.ReconnectIntervalSeconds; set => _inner.ReconnectIntervalSeconds = value; }

        /// <inheritdoc />
        public HeartbeatProbeMode ProbeMode => _inner.ProbeMode;

        /// <inheritdoc />
        public IHardwareAddressProvider? CommAddresses => _inner.CommAddresses;

        /// <inheritdoc />
        public DateTimeOffset? LastHeartbeatOkAt => _inner.LastHeartbeatOkAt;

        /// <inheritdoc />
        public Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default) => _inner.ProbeAliveAsync(cancellationToken);

        /// <inheritdoc />
        public event EventHandler<HardwareStateChangedEventArgs>? StateChanged
        {
            add => _inner.StateChanged += value;
            remove => _inner.StateChanged -= value;
        }

        /// <inheritdoc />
        public event EventHandler<HardwareLogEntry>? LogAppended
        {
            add => _inner.LogAppended += value;
            remove => _inner.LogAppended -= value;
        }

        /// <inheritdoc />
        public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => _inner.ConfigurationSnapshot;

        /// <inheritdoc />
        public IReadOnlyList<HardwareLogEntry> LogEntries => _inner.LogEntries;

        /// <inheritdoc />
        public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) => _inner.ConnectAsync(cancellationToken);

        /// <inheritdoc />
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => _inner.DisconnectAsync(cancellationToken);

        /// <inheritdoc />
        public void Dispose() => _inner.Dispose();

        #endregion

        #region 读写拦截

        /// <inheritdoc />
        public bool IsConnected => _inner.IsConnected;

        /// <inheritdoc />
        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
        {
            Check(address, AddressAccess.Read);
            return _inner.ReadAsync<T>(address, cancellationToken);
        }

        /// <inheritdoc />
        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
        {
            Check(address, AddressAccess.Write);
            return _inner.WriteAsync(address, value, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
        {
            Check(address, AddressAccess.Read);
            return _inner.ReadBitsAsync(address, count, cancellationToken);
        }

        /// <inheritdoc />
        public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
        {
            Check(address, AddressAccess.Write);
            return _inner.WriteBitAsync(address, value, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(addresses);
            foreach (string address in addresses)
            {
                Check(address, AddressAccess.Read);
            }

            return _inner.ReadManyAsync(addresses, cancellationToken);
        }

        #endregion

        #region 手动操作语义（按语义组合校验后整体转发，保持插件内部时序节拍）

        /// <inheritdoc />
        public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
        {
            Check(speedAddress, AddressAccess.Write);
            Check(directionAddress, AddressAccess.Write);
            return _inner.StartJogAsync(speedAddress, directionAddress, speed, cancellationToken);
        }

        /// <inheritdoc />
        public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
        {
            Check(directionAddress, AddressAccess.Write);
            return _inner.StopJogAsync(directionAddress, cancellationToken);
        }

        /// <inheritdoc />
        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
        {
            Check(resetAddress, AddressAccess.Write);
            return _inner.SetAxisResetAsync(resetAddress, active, cancellationToken);
        }

        /// <inheritdoc />
        public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
        {
            Check(alarmAddress, AddressAccess.Write);
            return _inner.ResetAlarmAsync(alarmAddress, cancellationToken);
        }

        /// <inheritdoc />
        public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
        {
            Check(autoSwitchAddress, AddressAccess.ReadWrite);
            return _inner.ToggleAutoManualAsync(autoSwitchAddress, cancellationToken);
        }

        /// <inheritdoc />
        public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
        {
            Check(shieldingAddress, AddressAccess.ReadWrite);
            return _inner.ToggleShieldingAsync(shieldingAddress, cancellationToken);
        }

        /// <inheritdoc />
        public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
        {
            Check(nowPositionAddress, AddressAccess.Read);
            Check(zeroPointSetAddress, AddressAccess.Write);
            return _inner.SetZeroPointAsync(nowPositionAddress, zeroPointSetAddress, cancellationToken);
        }

        #endregion
    }

    /// <summary>
    /// PLC 地址权限拒绝异常（模块声明的读写方向与本次操作不符时由 <see cref="PlcAccessGuard"/> 抛出）。
    /// </summary>
    public sealed class UnauthorizedPlcAccessException : UnauthorizedAccessException
    {
        /// <param name="message">已本地化的拒绝消息（含地址）</param>
        public UnauthorizedPlcAccessException(string message) : base(message)
        {
        }
    }
}
