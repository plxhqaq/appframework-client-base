// ============================================================================
//  文件：ServoPressSoftwareTrigger.cs
//  说明：纯软件触发逻辑（普通 / 双 IO）。
//        · 普通：软件监测 U5-17 启动运行 bit1 上升沿（防抖）后触发本轮；
//        · 双 IO：启动运行 bit1 + 第二触发点同时有效（窗口内激活、保持防抖）；
//        · 第二触发点默认原点信号（U5-17 bit9）；可配置为任意功能输入位（U5-17 bit n）
//          或物理输入端子（U5-15 SI1..SI12），便于后续改用闲置 IO；
//        · 触发后需释放输入重新武装，防止长按连发；
//        · 纯逻辑（不访问硬件），由状态机/单测驱动。
// ============================================================================

using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Runtime;

public enum ServoPressTriggerDecision
{
    None = 0,
    Trigger = 1
}

public sealed class ServoPressSoftwareTrigger
{
    private bool _latched;
    private DateTimeOffset? _startActiveSince;
    private DateTimeOffset? _secondActiveSince;
    private DateTimeOffset? _firstAnyActiveAt;
    private DateTimeOffset? _bothActiveSince;
    private bool _windowExpired;
    private bool _wasStartActive;
    private bool _wasSecondActive;

    /// <summary>最近一次评估的第二触发点状态（UI 指示）。</summary>
    public bool LastSecondTriggerActive { get; private set; }
    public bool LastStartActive { get; private set; }
    public bool LastWindowSatisfied { get; private set; }
    public bool IsLatched => _latched;

    public void Reset()
    {
        _latched = false;
        _startActiveSince = null;
        _secondActiveSince = null;
        _firstAnyActiveAt = null;
        _bothActiveSince = null;
        _windowExpired = false;
        _wasStartActive = false;
        _wasSecondActive = false;
        LastSecondTriggerActive = false;
        LastStartActive = false;
        LastWindowSatisfied = false;
    }

    /// <summary>读取第二触发点当前是否有效。</summary>
    public static bool GetSecondTriggerState(ServoPressSnapshot snapshot, ServoPressStationSection settings) =>
        settings.SecondTriggerSource switch
        {
            ServoPressSecondTriggerSource.FunctionalInput => snapshot.GetFunctionInputBit(settings.SecondTriggerFunctionalBit),
            ServoPressSecondTriggerSource.RawInput => snapshot.GetRawInputTerminal(settings.SecondTriggerRawInputIndex),
            _ => false
        };

    /// <summary>评估一次快照：满足触发条件返回 Trigger（同一次按下只返回一次）。</summary>
    public ServoPressTriggerDecision Evaluate(
        ServoPressSnapshot snapshot,
        ServoPressStationSection settings,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(settings);

        int debounceMs = Math.Max(0, settings.TriggerDebounceMs);
        bool start = snapshot.IsStartInput;
        bool second = settings.TriggerLogic == ServoPressSoftwareTriggerLogic.DualIo
            ? GetSecondTriggerState(snapshot, settings)
            : true;

        LastStartActive = start;
        LastSecondTriggerActive = second;

        if (settings.TriggerLogic == ServoPressSoftwareTriggerLogic.Normal)
        {
            LastWindowSatisfied = true;
            if (!start)
            {
                _startActiveSince = null;
                _wasStartActive = false;
                _latched = false;
                return ServoPressTriggerDecision.None;
            }

            if (!_wasStartActive)
            {
                _wasStartActive = true;
                _startActiveSince = now;
            }

            if (_startActiveSince is { } since && (now - since).TotalMilliseconds >= debounceMs && !_latched)
            {
                _latched = true;
                return ServoPressTriggerDecision.Trigger;
            }
            return ServoPressTriggerDecision.None;
        }

        // 双 IO：两输入均在同步窗口内激活，并同时保持防抖时间；触发后须全部释放才重新武装
        int windowMs = Math.Max(0, settings.DualIoTimingWindowMs);
        if (!start && !second)
        {
            _startActiveSince = null;
            _secondActiveSince = null;
            _firstAnyActiveAt = null;
            _bothActiveSince = null;
            _windowExpired = false;
            _wasStartActive = false;
            _wasSecondActive = false;
            _latched = false;
            LastWindowSatisfied = false;
            return ServoPressTriggerDecision.None;
        }

        if (start && !_wasStartActive)
        {
            _wasStartActive = true;
            _startActiveSince = now;
        }
        if (!start)
        {
            _wasStartActive = false;
            _startActiveSince = null;
        }

        if (second && !_wasSecondActive)
        {
            _wasSecondActive = true;
            _secondActiveSince = now;
        }
        if (!second)
        {
            _wasSecondActive = false;
            _secondActiveSince = null;
        }

        _firstAnyActiveAt ??= now;
        if (!_windowExpired && !(start && second) && (now - _firstAnyActiveAt.Value).TotalMilliseconds > windowMs)
        {
            // 第一输入激活后超过同步窗口，第二输入仍未到位 → 本次按下作废，必须全部释放重来
            _windowExpired = true;
        }

        if (start && second && !_windowExpired)
        {
            DateTimeOffset startSince = _startActiveSince ?? now;
            DateTimeOffset secondSince = _secondActiveSince ?? now;
            if (Math.Abs((secondSince - startSince).TotalMilliseconds) > windowMs)
            {
                _windowExpired = true;
            }
        }

        if (start && second && !_windowExpired)
        {
            _bothActiveSince ??= now;
            LastWindowSatisfied = true;
            if (_bothActiveSince is { } bothSince
                && (now - bothSince).TotalMilliseconds >= debounceMs
                && !_latched)
            {
                _latched = true;
                return ServoPressTriggerDecision.Trigger;
            }
        }
        else
        {
            _bothActiveSince = null;
            LastWindowSatisfied = false;
        }

        return ServoPressTriggerDecision.None;
    }
}

/// <summary>软件触发/武装前置条件检查（纯逻辑）。</summary>
public static class ServoPressArmInterlock
{
    /// <summary>检查是否允许武装/等待触发；返回 ok + 面向操作员的原因。</summary>
    public static (bool Ok, string Reason) Check(
        ServoPressSnapshot snapshot,
        ServoPressStationSection settings,
        bool profileDownloaded,
        bool serialValid)
    {
        if (!snapshot.HasData)
        {
            return (false, "压机未连接/无实时数据");
        }

        if (settings.RequireSerialNumberBeforeStart && !serialValid)
        {
            return (false, "请先扫描并校验序列号");
        }

        if (!profileDownloaded)
        {
            return (false, "档案尚未下发");
        }

        int state = snapshot.State;
        if (state == (int)ServoDriverState.StandbyManual)
        {
            return (false, "压机处于手动模式，请切换自动模式");
        }
        if (state == (int)ServoDriverState.Disable)
        {
            return (false, "压机未使能");
        }
        if (state == (int)ServoDriverState.ProductNg)
        {
            return (false, "压机产品 NG，请先“报警清除/复位回原”");
        }
        if (state is (int)ServoDriverState.EmergencyStop or (int)ServoDriverState.LightCurtainTrigger or (int)ServoDriverState.ServoError)
        {
            return (false, "压机处于急停/光幕/伺服故障状态，请先复位");
        }
        if (state == (int)ServoDriverState.Pause)
        {
            return (false, "压机处于暂停状态");
        }
        if (state != (int)ServoDriverState.StandbyAuto)
        {
            return (false, $"压机当前非自动待机状态（状态码 {state}）");
        }
        if (snapshot.NgCode != 0 || snapshot.IsNgSignal || snapshot.IsAlarmOutput)
        {
            return (false, snapshot.NgCode != 0 ? $"存在报警/NG 码 {snapshot.NgCode}：{ServoPressEnumText.ToFaultDisplayText(snapshot.NgCode)}" : "存在报警/NG 信号");
        }
        if (snapshot.IsBusy)
        {
            return (false, "压机正在运行");
        }
        if (snapshot.EnableState == 0 && snapshot.SoftwareEnableState == 0)
        {
            return (false, "压机未使能");
        }
        return (true, "可触发");
    }
}
