using AppFramework.Module.RightWiperMotor.Models;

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

/// <summary>单项测试结果在采集判定后即时上报，供主页表格实时显示。</summary>
public sealed class RightWiperNumericResultEventArgs : EventArgs
{
    public RightWiperNumericResultEventArgs(RightWiperNumericTestResult result)
    {
        Result = result;
    }

    public RightWiperNumericTestResult Result { get; }
}
