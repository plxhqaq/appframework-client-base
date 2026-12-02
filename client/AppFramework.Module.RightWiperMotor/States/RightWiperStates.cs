namespace AppFramework.Module.RightWiperMotor.States;

public static class RightWiperStates
{
    public const string Wait = "Wait";

    /// <summary>等待扫码：PLC 启动信号已到、本地无码且开启自动扫码，等扫码枪出码或超时。</summary>
    public const string ScanCheck = "ScanCheck";

    public const string Running = "Running";
    public const string Completed = "Completed";
}

public static class RightWiperEvents
{
    public const string Start = "Start";
    public const string ScanCheck = "ScanCheck";
    public const string Completed = "Completed";
    public const string Reset = "Reset";
}
