namespace AppFramework.Hardware.Abstractions;

/// <summary>
/// 硬件状态变更事件参数
/// </summary>
public sealed class HardwareStateChangedEventArgs : EventArgs
{
    /// <summary>
    /// 构造状态变更事件参数
    /// </summary>
    /// <param name="oldState">变更前状态</param>
    /// <param name="newState">变更后状态</param>
    public HardwareStateChangedEventArgs(HardwareConnectionState oldState, HardwareConnectionState newState)
    {
        OldState = oldState;
        NewState = newState;
    }

    /// <summary>
    /// 变更前状态
    /// </summary>
    public HardwareConnectionState OldState { get; }

    /// <summary>
    /// 变更后状态
    /// </summary>
    public HardwareConnectionState NewState { get; }
}
