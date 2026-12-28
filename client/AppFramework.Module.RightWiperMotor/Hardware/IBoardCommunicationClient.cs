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
    /// <summary>单条主板命令的外层看门狗上限（Android 设备硬件设置可调）。</summary>
    TimeSpan CommandWatchdog => TimeSpan.FromSeconds(60);

    /// <summary>相邻两条主板命令的最小间隔（Android 设备硬件设置可调；从上一条反馈返回起算）。</summary>
    TimeSpan CommandInterval => TimeSpan.Zero;

    Task<bool> ConnectAsync(CancellationToken cancellationToken = default);

    Task<int> ReadInt32Async(AdbDjiRegister register, CancellationToken cancellationToken = default);

    Task WriteInt32Async(AdbDjiRegister register, int value, CancellationToken cancellationToken = default);
}
