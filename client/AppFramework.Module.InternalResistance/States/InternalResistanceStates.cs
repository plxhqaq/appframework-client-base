namespace AppFramework.Module.InternalResistance;

/// <summary>本模块状态名（状态类本身在 Task 6 落地）。</summary>
public static class InternalResistanceStates
{
    public const string Wait = "Wait";
    public const string Testing = "Testing";
}

/// <summary>本模块状态机触发事件名。</summary>
public static class InternalResistanceEvents
{
    public const string Start = "Start";
    public const string Reset = "Reset";
}
