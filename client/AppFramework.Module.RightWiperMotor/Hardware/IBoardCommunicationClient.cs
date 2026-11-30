namespace AppFramework.Module.RightWiperMotor.Hardware;

public enum AdbDjiRegister
{
    RotatingMotorCurrent,
    OutputTerminalRotationalSpeed,
    PotentiometerVoltage,
    SteppingMotorSwingsOutCurrent,
    ZeroHallState,
    ProductLayoutControl,
    OutputTerminalRotationalSpeedControl,
}

public interface IBoardCommunicationClient
{
    Task<bool> ConnectAsync(CancellationToken cancellationToken = default);

    Task<int> ReadInt32Async(AdbDjiRegister register, CancellationToken cancellationToken = default);

    Task WriteInt32Async(AdbDjiRegister register, int value, CancellationToken cancellationToken = default);
}
