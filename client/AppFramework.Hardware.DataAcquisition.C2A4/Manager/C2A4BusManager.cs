// ============================================================================
//  文件：C2A4BusManager.cs
//  说明：C2A4 共享 EtherCAT 总线管理器（进程级单例）。
//        MiniEcatLib 的总线初始化 Mb_InitEcat 是进程级全局调用（一次枚举整条总线并
//        反馈从站数量），与「每个 CollectorConfig 建一个采集器实例」的框架模型冲突——
//        本管理器统一协调：多网口初始化幂等执行，NIC 集合未变则直接复用；原生读写调用
//        串行化（全局总线），供多个采集器实例共享。停机时统一停止各卡定时器模式。
//        另持有「采集器名 → 实际从站号」映射（由协调器按总线枚举顺序写入），
//        采集器据此读取自己那张卡，不依赖配置里手填的从站号。
//        无硬件（DllNotFound/枚举 0 从站）时初始化返回 false，采集器据此降级为连接失败，
//        绝不抛异常击穿宿主。
// ============================================================================

using System.Collections.Concurrent;
using AppFramework.Hardware.DataAcquisition.C2A4.Interop;

namespace AppFramework.Hardware.DataAcquisition.C2A4.Manager;

/// <summary>
/// C2A4 共享总线管理器（进程级单例，幂等多网口初始化 + 原生调用串行化）。
/// </summary>
public sealed class C2A4BusManager
{
    /// <summary>全局单例（DI 亦注册同一实例，跨采集器共享进程级总线状态）</summary>
    public static C2A4BusManager Instance { get; } = new();

    private readonly object _initLock = new();
    private readonly object _nativeLock = new();
    private readonly ConcurrentDictionary<string, int> _slaveNoByCollector = new(StringComparer.OrdinalIgnoreCase);
    private string? _initializedNicKey;
    private int _cardCount;

    private C2A4BusManager()
    {
    }

    /// <summary>已枚举的采集卡（从站）数量（未初始化为 0）</summary>
    public int CardCount
    {
        get
        {
            lock (_initLock)
            {
                return _cardCount;
            }
        }
    }

    /// <summary>总线是否已成功初始化</summary>
    public bool IsInitialized
    {
        get
        {
            lock (_initLock)
            {
                return _initializedNicKey is not null && _cardCount > 0;
            }
        }
    }

    /// <summary>
    /// 登记「采集器名称 → 实际从站号」映射（每次就绪检查由协调器全量覆写）。
    /// </summary>
    /// <param name="bindings">采集器名称与从站号（1 起）的对应集合</param>
    public void SetCardBindings(IEnumerable<KeyValuePair<string, int>> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        // 全量覆写：配置增删/换序后旧名字不得残留
        _slaveNoByCollector.Clear();
        foreach (KeyValuePair<string, int> binding in bindings)
        {
            if (!string.IsNullOrWhiteSpace(binding.Key) && binding.Value >= 1)
            {
                _slaveNoByCollector[binding.Key] = binding.Value;
            }
        }
    }

    /// <summary>
    /// 取指定采集器实例在总线上的实际从站号。
    /// 未登记（总线未就绪或该采集器不在配置中）返回 false。
    /// </summary>
    /// <param name="collectorName">采集器名称</param>
    /// <param name="slaveNo">实际从站号（1 起）</param>
    public bool TryGetSlaveNo(string collectorName, out int slaveNo)
    {
        slaveNo = 0;
        return !string.IsNullOrWhiteSpace(collectorName)
            && _slaveNoByCollector.TryGetValue(collectorName, out slaveNo);
    }

    /// <summary>已登记的映射快照（诊断日志用）。</summary>
    public IReadOnlyDictionary<string, int> CardBindings => _slaveNoByCollector;

    /// <summary>
    /// 幂等多网口初始化：首次（或网卡集合变化后）拼串调 Mb_SelectNetCardsByString →
    /// Mb_InitEcat → Mb_C2A4_InitAnalogCal；同网卡集合已成功初始化则直接返回。
    /// </summary>
    /// <param name="networkPorts">多网卡描述串（';' 分隔；空 = 系统全部）</param>
    /// <returns>初始化成功（枚举到 ≥1 从站）返回 true；无硬件/未枚举到从站返回 false</returns>
    public bool EnsureInitialized(string networkPorts)
    {
        string nicKey = NormalizeNic(networkPorts);

        lock (_initLock)
        {
            if (_initializedNicKey == nicKey && _cardCount > 0)
            {
                return true;
            }

            try
            {
                MiniEcatLib.Mb_SelectNetCardsByString(nicKey);

                int cardNum = 0;
                MiniEcatLib.Mb_InitEcat(ref cardNum, 0);
                if (cardNum == 0)
                {
                    // 未发现总线/无硬件：清除旧状态，判失败（调用方降级为连接失败）
                    _initializedNicKey = null;
                    _cardCount = 0;
                    return false;
                }

                MiniEcatLib.Mb_C2A4_InitAnalogCal(cardNum);
                _cardCount = cardNum;
                _initializedNicKey = nicKey;
                return true;
            }
            catch (DllNotFoundException)
            {
                _initializedNicKey = null;
                _cardCount = 0;
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                _initializedNicKey = null;
                _cardCount = 0;
                return false;
            }
        }
    }

    /// <summary>
    /// 读取指定从站模拟量原始值（原生调用串行化）。
    /// </summary>
    /// <param name="slaveId">从站号（自 1 开始）</param>
    /// <param name="channel">模拟量通道号</param>
    /// <param name="value">读回的原始 short 值（失败为 0）</param>
    /// <returns>读取成功返回 true</returns>
    public bool TryReadAnalog(int slaveId, int channel, out short value)
    {
        value = 0;
        if (!IsInitialized)
        {
            return false;
        }

        lock (_nativeLock)
        {
            try
            {
                MiniEcatLib.Mb_C2A4_GetAnalogInput(slaveId, channel, ref value);
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 读取指定从站编码器原始值（原生调用串行化）。
    /// </summary>
    /// <param name="slaveId">从站号（自 1 开始）</param>
    /// <param name="channel">编码器通道号</param>
    /// <param name="value">读回的编码器计数（失败为 0）</param>
    /// <returns>读取成功返回 true</returns>
    public bool TryReadEncoder(int slaveId, int channel, out int value)
    {
        value = 0;
        if (!IsInitialized)
        {
            return false;
        }

        lock (_nativeLock)
        {
            try
            {
                MiniEcatLib.Mb_C2A4_GetEncoderData(slaveId, channel, ref value);
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 设定指定从站编码器当前值（硬件清零，写 0）。原生调用串行化。
    /// </summary>
    /// <param name="slaveId">从站号（自 1 开始）</param>
    /// <param name="channel">编码器通道号</param>
    /// <param name="value">设定值</param>
    /// <returns>执行成功返回 true</returns>
    public bool TrySetEncoder(int slaveId, int channel, int value)
    {
        if (!IsInitialized)
        {
            return false;
        }

        lock (_nativeLock)
        {
            try
            {
                MiniEcatLib.Mb_C2A4_SetEncoderData(slaveId, channel, value);
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    /// <summary>停止定时器采集模式（采集器停机时统一调用，原生调用串行化）。</summary>
    /// <param name="slaveId">从站号（自 1 开始）</param>
    public void StopTimerMode(int slaveId)
    {
        if (!IsInitialized)
        {
            return;
        }

        lock (_nativeLock)
        {
            try
            {
                MiniEcatLib.Mb_C2A4_StopTimerMode(slaveId);
            }
            catch (DllNotFoundException)
            {
                // 无硬件：忽略
            }
            catch (EntryPointNotFoundException)
            {
                // 驱动版本不含该入口：忽略
            }
        }
    }

    /// <summary>
    /// 统一启动单卡采样定时器：先停旧模式 → 短暂延时（对齐老程序 500ms 重入间隔）→ 设定时器模式并启动。
    /// 由协调器在总线初始化后对每卡依次调用（采样率启动集中归协调器，采集器不再自行触发）。
    /// </summary>
    /// <param name="slaveId">从站号（自 1 开始）</param>
    /// <param name="rate">采样频率（Hz）</param>
    /// <returns>启动成功返回 true；无硬件/入口缺失返回 false</returns>
    public bool StartCardTimer(int slaveId, int rate)
    {
        if (!IsInitialized)
        {
            return false;
        }

        try
        {
            // 停 → 短暂延时 → 设（忠实老程序 L1971-1976：避免定时器模式重入抖动）
            StopTimerMode(slaveId);
            Thread.Sleep(500);

            lock (_nativeLock)
            {
                MiniEcatLib.Mb_C2A4_SetTimerMode(slaveId, rate);
                MiniEcatLib.Mb_C2A4_StartCol(slaveId);
            }
            return true;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// 停止全部卡定时器模式（重启前调用，原生调用串行化；逐卡容错）。
    /// </summary>
    /// <param name="slaveIds">从站号集合</param>
    public void StopAllTimers(IEnumerable<int> slaveIds)
    {
        ArgumentNullException.ThrowIfNull(slaveIds);
        foreach (int slaveId in slaveIds)
        {
            StopTimerMode(slaveId);
        }
    }

    /// <summary>
    /// FIFO 水位批量读取：先 <c>GetFifoCount</c> 判水位，达到 <c>readCount = Max(floor(rate*0.3), 100)</c>
    /// 才一次 <c>GetSyncColData</c> 批量读回 4 模拟 + 2 编码器（各 ref 传预分配缓冲首元素）。
    /// 忠实老程序 <c>CollectCardDataAsync</c>；整体串行化于全局总线锁。
    /// </summary>
    /// <param name="slaveId">从站号（自 1 开始）</param>
    /// <param name="rate">本卡标称采样率（Hz，用于算批量阈值）</param>
    /// <param name="analog0">模拟量 0 预分配缓冲（长度 ≥ 缓冲上限）</param>
    /// <param name="analog1">模拟量 1 预分配缓冲</param>
    /// <param name="analog2">模拟量 2 预分配缓冲</param>
    /// <param name="analog3">模拟量 3 预分配缓冲</param>
    /// <param name="encoder0">编码器 0 预分配缓冲</param>
    /// <param name="encoder1">编码器 1 预分配缓冲</param>
    /// <param name="sampleCount">out：本次批量读回的采样点数（未达阈值为 0）</param>
    /// <param name="fifoCount">out：读回前的 FIFO 水位（供溢出告警判断）</param>
    /// <returns>原生调用成功返回 true（含无新数据 sampleCount=0）；总线未就绪/入口缺失返回 false</returns>
    public bool TryReadBatch(
        int slaveId, int rate,
        int[] analog0, int[] analog1, int[] analog2, int[] analog3,
        int[] encoder0, int[] encoder1,
        out int sampleCount, out int fifoCount)
    {
        sampleCount = 0;
        fifoCount = 0;
        if (!IsInitialized)
        {
            return false;
        }

        lock (_nativeLock)
        {
            try
            {
                MiniEcatLib.Mb_C2A4_GetFifoCount(slaveId, ref fifoCount);

                int readCount = Math.Max((int)Math.Floor(rate * 0.3), 100);
                if (fifoCount < readCount)
                {
                    // 未达批量阈值：无新数据（非错误）
                    return true;
                }

                int dataCnt = 0;
                MiniEcatLib.Mb_C2A4_GetSyncColData(
                    slaveId, ref dataCnt,
                    ref analog0[0], ref analog1[0], ref analog2[0], ref analog3[0],
                    ref encoder0[0], ref encoder1[0]);

                // 防越界：以缓冲长度为硬上限
                if (dataCnt < 0)
                {
                    dataCnt = 0;
                }
                if (dataCnt > analog0.Length)
                {
                    dataCnt = analog0.Length;
                }

                sampleCount = dataCnt;
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    /// <summary>FIFO 近似满告警水位（老程序假设容量 16384，达 90% 记录告警）。</summary>
    public const int FifoCapacity = 16384;

    /// <summary>FIFO 溢出告警阈值（容量的 90%）。</summary>
    public const int FifoWarnThreshold = (int)(FifoCapacity * 0.9);

    /// <summary>归一化网卡串（Trim 尾部多余 ';' 与空白），作为幂等初始化键。</summary>
    private static string NormalizeNic(string networkPorts)
        => (networkPorts ?? string.Empty).Trim().TrimEnd(';');
}
