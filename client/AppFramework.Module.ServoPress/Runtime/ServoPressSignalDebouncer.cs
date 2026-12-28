// ============================================================================
//  文件：ServoPressSignalDebouncer.cs
//  说明：通讯交互信号防抖（状态/NG/OK/完成/报警/使能/当前步/输出位等）。
//        模拟量（位置/压力/速度/电压）实时透传不防抖；离散交互信号需连续稳定
//        SignalDebounceMs（默认 100ms）后才切换，期间保留上一次被采信值。
//        触发输入位（U5-15/U5-17）由 ServoPressSoftwareTrigger 的 TriggerDebounceMs
//        单独防抖，不在此重复过滤，避免双重延迟。
// ============================================================================

namespace AppFramework.Module.ServoPress.Runtime;

public sealed class ServoPressSignalDebouncer
{
    private ServoPressSnapshot? _accepted;
    private ServoPressSnapshot? _pending;
    private DateTimeOffset _pendingSince;

    public bool HasPending => _pending is not null;

    public void Reset()
    {
        _accepted = null;
        _pending = null;
        _pendingSince = default;
    }

    /// <summary>对一次快照应用防抖；返回可用于状态机/UI 的稳定快照。</summary>
    public ServoPressSnapshot Apply(ServoPressSnapshot incoming, int debounceMs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        if (debounceMs <= 0)
        {
            _accepted = incoming;
            _pending = null;
            return incoming;
        }

        if (_accepted is null)
        {
            _accepted = incoming;
            return incoming;
        }

        if (SameDiscrete(incoming, _accepted))
        {
            _pending = null;
            return incoming;
        }

        if (_pending is not null && SameDiscrete(incoming, _pending))
        {
            if ((now - _pendingSince).TotalMilliseconds >= debounceMs)
            {
                _accepted = incoming;
                _pending = null;
                return incoming;
            }
            return MergeDiscrete(_accepted, incoming);
        }

        _pending = incoming;
        _pendingSince = now;
        return MergeDiscrete(_accepted, incoming);
    }

    private static bool SameDiscrete(ServoPressSnapshot a, ServoPressSnapshot b) =>
        a.EnableState == b.EnableState
        && a.State == b.State
        && a.CurrentStep == b.CurrentStep
        && a.TriggerWindow == b.TriggerWindow
        && a.NgCode == b.NgCode
        && a.OutputPortBits == b.OutputPortBits
        && a.OutputFunctionPortBits == b.OutputFunctionPortBits
        && a.OutputFunctionStateBits == b.OutputFunctionStateBits;

    private static ServoPressSnapshot MergeDiscrete(ServoPressSnapshot accepted, ServoPressSnapshot incoming) =>
        incoming with
        {
            EnableState = accepted.EnableState,
            State = accepted.State,
            CurrentStep = accepted.CurrentStep,
            TriggerWindow = accepted.TriggerWindow,
            NgCode = accepted.NgCode,
            OutputPortBits = accepted.OutputPortBits,
            OutputFunctionPortBits = accepted.OutputFunctionPortBits,
            OutputFunctionStateBits = accepted.OutputFunctionStateBits
        };
}
