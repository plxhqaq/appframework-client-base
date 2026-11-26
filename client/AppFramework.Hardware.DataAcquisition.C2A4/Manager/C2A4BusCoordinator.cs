// ============================================================================
//  文件：C2A4BusCoordinator.cs
//  说明：C2A4 跨卡总线协调器（实现 ICollectorBusCoordinator，进程级单例）。
//        C2A4 走 EtherCAT 总线，Mb_InitEcat 按「网卡拼接顺序」自 1 连续分配从站号，且各卡
//        定时器必须一起启动/重启。本协调器读取全部 TypeId=C2A4 采集卡配置 → 交给
//        C2A4CardPlan 编址（配置的 SlaveId 只决定顺序，实际从站号统一分配为 1..N：重复值
//        按采集器列表顺序错开，不再多卡抢读同一从站）→ 依此顺序取各卡所选网卡描述串以
//        ';' 拼接 → 调 C2A4BusManager.EnsureInitialized 一次全局初始化 → 登记
//        「采集器名 → 实际从站号」映射 → 对每卡 StartCardTimer。
//        以「网卡串 + 实际编址/速率集合」为幂等键；Restart 按上次实际启动过的从站号停表后
//        重走就绪流程。无硬件/枚举 0 从站返回 false，采集器据此降级为连接失败，绝不抛异常。
// ============================================================================

using System.Globalization;
using System.Text;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Hardware.DataAcquisition.C2A4.Manager;

/// <summary>
/// C2A4 跨卡总线协调器：集中完成全部 C2A4 卡的全局初始化与统一启动/重启。
/// </summary>
public sealed class C2A4BusCoordinator : ICollectorBusCoordinator
{
    private const string LogSource = "C2A4Bus";

    private readonly IConfigManager _configManager;
    private readonly C2A4BusManager _bus;

    private readonly object _gate = new();
    private readonly HashSet<int> _startedSlaveNos = [];
    private string? _readyKey;

    /// <param name="configManager">配置管理器（读取全部采集卡配置）</param>
    public C2A4BusCoordinator(IConfigManager configManager)
    {
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _bus = C2A4BusManager.Instance;
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.C2A4;

    /// <inheritdoc />
    public bool EnsureBusReady()
    {
        lock (_gate)
        {
            IReadOnlyList<C2A4CardSlot> cards = LoadCards();
            if (cards.Count == 0)
            {
                // 无 C2A4 卡配置：无从初始化，判不就绪（调用方降级）
                AppLogger.Warn("未配置任何 C2A4 采集卡，总线不就绪。", LogSource, category: LogCategory.Device);
                return false;
            }

            if (C2A4CardPlan.NeedsNormalization(cards))
            {
                AppLogger.Warn(
                    $"C2A4 从站号配置存在重复或缺口，已按「从站号升序 + 采集器列表顺序」重排为 1..{cards.Count}（{DescribeMapping(cards)}），避免多张卡抢占同一从站。",
                    LogSource, category: LogCategory.Device);
            }

            string combinedPorts = BuildCombinedPorts(cards);
            string key = BuildIdempotencyKey(cards, combinedPorts);

            // 每次就绪检查都刷新「采集器名 → 实际从站号」映射：采集器连接时据此读取，
            // 不再用配置值猜总线位置（配置值只决定拼接/启动顺序）。
            _bus.SetCardBindings(cards.Select(c => new KeyValuePair<string, int>(c.Name, c.SlaveNo)));

            if (_readyKey == key && _bus.IsInitialized)
            {
                return true;
            }

            // 全局初始化（按拼接顺序分配从站号，与编址计划一致）
            if (!_bus.EnsureInitialized(combinedPorts))
            {
                _readyKey = null;
                AppLogger.Warn($"C2A4 总线初始化失败（网卡串：{combinedPorts}；未枚举到采集卡或无可用网口）。", LogSource, category: LogCategory.Device);
                return false;
            }

            // 逐卡统一启动采样定时器（总线协议要求一起启动）
            foreach (C2A4CardSlot card in cards)
            {
                if (_bus.StartCardTimer(card.SlaveNo, card.SampleRateHz))
                {
                    _startedSlaveNos.Add(card.SlaveNo);
                }
                else
                {
                    AppLogger.Warn($"C2A4 卡启动定时器失败（从站号 {card.SlaveNo}，采集器“{card.Name}”，Rate={card.SampleRateHz}）。", LogSource, category: LogCategory.Device);
                }
            }

            _readyKey = key;
            AppLogger.Info(
                $"C2A4 总线就绪：配置 {cards.Count} 张卡，总线枚举 {_bus.CardCount} 个从站，映射=[{DescribeMapping(cards)}]，网卡串=[{combinedPorts}]。",
                LogSource, category: LogCategory.Device);

            if (cards.Count > _bus.CardCount)
            {
                AppLogger.Warn(
                    $"C2A4 配置张数（{cards.Count}）多于总线枚举到的从站数（{_bus.CardCount}），从站号大于 {_bus.CardCount} 的采集器将读不到数据（请核对各卡网口选择与实卡数量）。",
                    LogSource, category: LogCategory.Device);
            }

            return true;
        }
    }

    /// <inheritdoc />
    public void Restart()
    {
        lock (_gate)
        {
            // 按「上次实际启动过」的从站号停表：配置增删/换序后新旧编号可能错位，
            // 只按当前配置停会漏停被删除或换了位置的那张卡。
            _bus.StopAllTimers(_startedSlaveNos);
            _startedSlaveNos.Clear();
            _readyKey = null; // 清幂等键，强制重走初始化
        }

        EnsureBusReady();
    }

    /// <summary>
    /// 读取全部 TypeId=C2A4 配置，交给 <see cref="C2A4CardPlan"/> 编址：
    /// 配置的从站号只决定顺序，实际从站号连续分配为 1..N（重复值按列表顺序错开）。
    /// </summary>
    private IReadOnlyList<C2A4CardSlot> LoadCards()
    {
        HardwareSettings hardware = _configManager.ReadHardware();

        var configs = new List<C2A4CardConfig>();
        foreach (CollectorConfig config in hardware.Collectors)
        {
            if (!string.Equals(config.TypeId, HardwareDeviceTypes.C2A4, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            configs.Add(new C2A4CardConfig(
                config.Name,
                GetSlaveId(config),
                GetPort(config),
                GetSampleRate(config)));
        }

        return C2A4CardPlan.Assign(configs);
    }

    /// <summary>映射摘要「采集器名#实际从站号」，配置值被规范化时附注「配置N」，供日志核对多卡对应关系。</summary>
    private static string DescribeMapping(IReadOnlyList<C2A4CardSlot> cards)
        => string.Join("、", cards.Select(card => card.ConfiguredSlaveId == card.SlaveNo
            ? $"{card.Name}#{card.SlaveNo}"
            : $"{card.Name}#{card.SlaveNo}(配置{card.ConfiguredSlaveId})"));

    /// <summary>按排序后的顺序取各卡网卡描述串以 ';' 拼接（空串跳过）。</summary>
    private static string BuildCombinedPorts(IReadOnlyList<C2A4CardSlot> cards)
    {
        var parts = new List<string>();
        foreach (C2A4CardSlot card in cards)
        {
            if (!string.IsNullOrWhiteSpace(card.NetworkPorts))
            {
                parts.Add(card.NetworkPorts.Trim().TrimEnd(';'));
            }
        }

        return string.Join(";", parts);
    }

    /// <summary>幂等键：网卡串 + 各卡「实际从站号:Rate」有序集合签名。</summary>
    private static string BuildIdempotencyKey(IReadOnlyList<C2A4CardSlot> cards, string combinedPorts)
    {
        var sb = new StringBuilder();
        sb.Append(combinedPorts).Append('|');
        foreach (C2A4CardSlot card in cards)
        {
            sb.Append(card.SlaveNo).Append(':').Append(card.SampleRateHz).Append(',');
        }

        return sb.ToString();
    }

    private static int GetSlaveId(CollectorConfig config)
    {
        int value = ParseInt(config, "SlaveId", 1);
        return value < 1 ? 1 : value > 65535 ? 65535 : value;
    }

    private static int GetSampleRate(CollectorConfig config)
    {
        int value = ParseInt(config, "SampleRateHz", 1000);
        return value < 1 ? 1 : value > 30000 ? 30000 : value;
    }

    private static string GetPort(CollectorConfig config)
        => config.Settings.TryGetValue("NetworkPorts", out string? port) && !string.IsNullOrWhiteSpace(port)
            ? port
            : string.Empty;

    private static int ParseInt(CollectorConfig config, string key, int fallback)
        => config.Settings.TryGetValue(key, out string? raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : fallback;
}
