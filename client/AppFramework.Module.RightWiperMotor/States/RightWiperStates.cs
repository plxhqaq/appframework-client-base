namespace AppFramework.Module.RightWiperMotor.States;

public static class RightWiperStates
{
    public const string Wait = "Wait";
    public const string Running = "Running";
    public const string Completed = "Completed";
}

public static class RightWiperEvents
{
    public const string Start = "Start";
    public const string Completed = "Completed";
    public const string Reset = "Reset";
}
