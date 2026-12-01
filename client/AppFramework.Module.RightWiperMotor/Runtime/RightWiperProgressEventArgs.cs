namespace AppFramework.Module.RightWiperMotor.Runtime;

/// <summary>右边刷测试进度事件参数。</summary>
public sealed class RightWiperProgressEventArgs : EventArgs
{
    public RightWiperProgressEventArgs(string message, DateTime reportedAt)
    {
        Message = message;
        ReportedAt = reportedAt;
    }

    public string Message { get; }
    public DateTime ReportedAt { get; }
}
