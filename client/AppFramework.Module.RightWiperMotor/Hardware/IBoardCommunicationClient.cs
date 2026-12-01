using AppFramework.Hardware.Android;

namespace AppFramework.Module.RightWiperMotor.Hardware;

public enum AdbDjiRegister
{
    RotatingMotorCurrent,
    OutputTerminalRotationalSpeed,
    PotentiometerVoltage,
    SteppingMotorSwingsOutCurrent,
    ProductLayoutControl,

    /// <summary>右边刷旋转电机电压控制（mV），TR194 参数表 `TW@side_brush_vol_ctrl_r`。</summary>
    RotationalVoltageControl,

    /// <summary>视觉检测：输出端转速控制（TR155 闭环空载）。</summary>
    OutputTerminalRotationalSpeedControl,

    /// <summary>视觉检测：零位霍尔状态。</summary>
    ZeroHallState,
}

public interface IBoardCommunicationClient
{
    Task<bool> ConnectAsync(CancellationToken cancellationToken = default);

    Task<int> ReadInt32Async(AdbDjiRegister register, CancellationToken cancellationToken = default);

    Task<int> ReadInt32Async(AdbDjiRegister register, AndroidCommandKind kind, CancellationToken cancellationToken = default)
        => ReadInt32Async(register, cancellationToken);

    Task WriteInt32Async(AdbDjiRegister register, int value, CancellationToken cancellationToken = default);

    Task WriteInt32Async(AdbDjiRegister register, int value, AndroidCommandKind kind, CancellationToken cancellationToken = default)
        => WriteInt32Async(register, value, cancellationToken);
}
