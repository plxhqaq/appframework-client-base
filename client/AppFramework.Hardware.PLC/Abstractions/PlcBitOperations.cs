using System.Globalization;
using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Hardware.PLC.Abstractions;

/// <summary>位信号形态：整字取值 / 独立位设备 / 字内位（读改写或一次整字写入）。</summary>
public enum PlcSignalMode
{
    /// <summary>字内某一位：基恩士用 DM{addr}.{bit}，Modbus 用保持寄存器地址 + 位号读改写。</summary>
    WordBit = 0,
    /// <summary>独立位地址：基恩士 MR{n}，Modbus 线圈数字地址。</summary>
    StandaloneBit = 1,
    /// <summary>整字信号（旧字协议：应答字/结果字）。</summary>
    Word = 2
}

/// <summary>一次信号访问描述（地址为已解析的物理写法，字内位信号 Address 是整字地址）。</summary>
public readonly record struct PlcSignalAddress(PlcSignalMode Mode, string Address, int BitIndex = 0)
{
    public bool IsBit => Mode is PlcSignalMode.WordBit or PlcSignalMode.StandaloneBit;

    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Address)) return false;
        return Mode != PlcSignalMode.WordBit || BitIndex is >= 0 and <= 15;
    }
}

/// <summary>通用 16 位字位操作（打包/解包/置位/清零/脉冲值）与上升沿检测，供字/位握手共用。</summary>
public static class PlcBitOperations
{
    public static bool GetBit(ushort value, int bitIndex)
    {
        ValidateBitIndex(bitIndex);
        return (value & BitMask(bitIndex)) != 0;
    }

    public static ushort SetBit(ushort value, int bitIndex)
    {
        ValidateBitIndex(bitIndex);
        return (ushort)(value | BitMask(bitIndex));
    }

    public static ushort ClearBit(ushort value, int bitIndex)
    {
        ValidateBitIndex(bitIndex);
        return (ushort)(value & ~BitMask(bitIndex));
    }

    /// <summary>构造“位上升沿”写入值：该位写 1，其余位保持原值。</summary>
    public static ushort PulseBit(ushort value, int bitIndex) => SetBit(value, bitIndex);

    /// <summary>一次写入多个位（用于位模式下结果+完成同字原子写入）。</summary>
    public static ushort Combine(ushort value, params (int BitIndex, bool Value)[] bits)
    {
        ArgumentNullException.ThrowIfNull(bits);
        ushort result = value;
        foreach ((int bitIndex, bool bitValue) in bits)
        {
            result = bitValue ? SetBit(result, bitIndex) : ClearBit(result, bitIndex);
        }
        return result;
    }

    public static bool[] Unpack(ushort value, int count = 16)
    {
        if (count is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(count));
        bool[] bits = new bool[count];
        for (int i = 0; i < count; i++) bits[i] = GetBit(value, i);
        return bits;
    }

    public static ushort Pack(IEnumerable<bool> bits)
    {
        ArgumentNullException.ThrowIfNull(bits);
        ushort value = 0;
        int index = 0;
        foreach (bool bit in bits)
        {
            if (index > 15) throw new ArgumentOutOfRangeException(nameof(bits), "最多打包 16 位");
            if (bit) value = SetBit(value, index);
            index++;
        }
        return value;
    }

    public static ushort BitMask(int bitIndex)
    {
        ValidateBitIndex(bitIndex);
        return (ushort)(1 << bitIndex);
    }

    private static void ValidateBitIndex(int bitIndex)
    {
        if (bitIndex is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(bitIndex), bitIndex, "位号必须在 0–15");
    }
}

/// <summary>0→1 上升沿检测器（首次采样不产生上升沿；Reset 后重新建立基线）。</summary>
public sealed class RisingEdgeDetector
{
    private readonly object _sync = new();
    private bool _hasPrevious;
    private bool _previous;

    public bool HasPrevious
    {
        get { lock (_sync) return _hasPrevious; }
    }

    public bool Update(bool current)
    {
        lock (_sync)
        {
            bool rising = _hasPrevious && !_previous && current;
            _previous = current;
            _hasPrevious = true;
            return rising;
        }
    }

    public bool UpdateWord(ushort value, int bitIndex) => Update(PlcBitOperations.GetBit(value, bitIndex));

    public void Reset()
    {
        lock (_sync)
        {
            _hasPrevious = false;
            _previous = false;
        }
    }
}

/// <summary>
/// 工站内部 PLC 心跳监视器：与硬件层 PLC 连接心跳相互独立，
/// 按周期写心跳信号并检测 PLC 回写/回显超时，超时后可恢复而不重启进程。
/// </summary>
public sealed class PlcHeartbeatMonitor
{
    private readonly object _sync = new();
    private DateTimeOffset? _lastWritten;
    private DateTimeOffset? _lastAcknowledged;
    private bool _timedOut;

    public PlcHeartbeatMonitor(TimeSpan period, TimeSpan timeout, DateTimeOffset? now = null)
    {
        if (period <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(period));
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        Period = period;
        Timeout = timeout;
        DateTimeOffset baseline = now ?? DateTimeOffset.UtcNow;
        _lastWritten = baseline;
        _lastAcknowledged = baseline;
    }

    public TimeSpan Period { get; }
    public TimeSpan Timeout { get; }

    public bool IsTimedOut
    {
        get { lock (_sync) return _timedOut; }
    }

    public DateTimeOffset? LastWritten { get { lock (_sync) return _lastWritten; } }
    public DateTimeOffset? LastAcknowledged { get { lock (_sync) return _lastAcknowledged; } }

    public bool IsWriteDue(DateTimeOffset now)
    {
        lock (_sync) return _lastWritten is null || now - _lastWritten.Value >= Period;
    }

    public void MarkWritten(DateTimeOffset now)
    {
        lock (_sync) _lastWritten = now;
    }

    /// <summary>收到 PLC 应答/回显：刷新确认时间并退出超时状态。</summary>
    public void MarkAcknowledged(DateTimeOffset now)
    {
        lock (_sync)
        {
            _lastAcknowledged = now;
            _timedOut = false;
        }
    }

    /// <summary>判定是否超过超时窗口仍未收到确认（以最后一次确认为准，周期写入不刷新超时窗口）。</summary>
    public bool EvaluateTimeout(DateTimeOffset now)
    {
        lock (_sync)
        {
            DateTimeOffset mark = _lastAcknowledged ?? _lastWritten ?? now;
            _timedOut = now - mark > Timeout;
            return _timedOut;
        }
    }
}
