namespace AppFramework.Module.RightWiperMotor.Runtime;

/// <summary>
/// PLC 报警信号成立时抛出：用于把「报警中止」与普通测试失败区分开，
/// 以便按老程序复位流程收尾（回待机、不下发受控失败提示），并交由框架右下角报警卡片呈现。
/// </summary>
public sealed class RightWiperPlcAlarmException : InvalidOperationException
{
    public RightWiperPlcAlarmException(string message) : base(message)
    {
    }
}
