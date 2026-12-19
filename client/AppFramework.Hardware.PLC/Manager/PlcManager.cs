using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Hardware.PLC.Manager
{
    /// <summary>
    /// PLC 管理器：统一硬件注册表（<see cref="IHardwareRegistry"/>）之上的<b>只读类型化视图</b>（G5-2 / C1）。
    /// 不再自持实例、不再释放实例——PLC 客户端由注册表统一持有与释放；本视图仅按 PLC 类别投影并提供
    /// 按名查找与「连接全部/断开全部」的批量操作。线程安全（读穿透注册表实时快照）。
    /// </summary>
    public sealed class PlcManager : IPlcManager
    {
        private readonly IHardwareRegistry _registry;

        /// <param name="registry">统一硬件注册表（PLC 实例的唯一事实源）</param>
        public PlcManager(IHardwareRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        /// <summary>当前注册表内的全部 PLC 客户端（按类型投影）。</summary>
        private IEnumerable<IPlcClient> Plcs => _registry.Devices.OfType<IPlcClient>();

        /// <inheritdoc />
        public IPlcClient Get(string name)
        {
            return GetOrDefault(name) ?? throw new KeyNotFoundException(
                string.Format(LanguageManager.Instance["EXC_PlcNotFound"], name));
        }

        /// <inheritdoc />
        public IPlcClient? GetOrDefault(string name)
        {
            // 空/空白名 = 未绑定（无 PLC 部署、工位未指定 PLC 等业务常态）：按「不存在」返回 null，
            // 与 StateMachineManager / HardwareDeviceManager 的 GetOrDefault 口径一致。
            // 曾用 ThrowIfNullOrWhiteSpace 抛 ArgumentException，使「无 PLC」配置下的工位热重绑整体失败。
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            return Plcs.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<string, IPlcClient> GetAll()
        {
            Dictionary<string, IPlcClient> map = new(StringComparer.OrdinalIgnoreCase);
            foreach (IPlcClient plc in Plcs)
            {
                map[plc.Name] = plc;
            }
            return map;
        }

        /// <inheritdoc />
        public async Task ConnectAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (IPlcClient plc in Plcs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (plc.AutoStart && plc.State is HardwareConnectionState.Disconnected or HardwareConnectionState.Error)
                {
                    try
                    {
                        await plc.ConnectAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 单个失败继续下一个，不中断整体流程
                    }
                }
            }
        }

        /// <inheritdoc />
        public async Task DisconnectAllAsync(CancellationToken cancellationToken = default)
        {
            foreach (IPlcClient plc in Plcs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (plc.State is HardwareConnectionState.Connected or HardwareConnectionState.Connecting)
                {
                    try
                    {
                        await plc.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 单个失败继续下一个，不中断整体流程
                    }
                }
            }
        }
    }
}
