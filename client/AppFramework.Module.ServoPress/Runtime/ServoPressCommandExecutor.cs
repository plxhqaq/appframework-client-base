// ============================================================================
//  文件：ServoPressCommandExecutor.cs
//  说明：伺服压机命令/脉冲执行器（F0/F1/F3/F4 触发参数）。
//        约定：非幂等触发/命令不盲目重发；写 1 → 保持脉宽 → 写 0（或按寄存器语义保持），
//        由状态机/界面再做快照状态确认。所有写走 High 优先级。
// ============================================================================

using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Runtime;

public static class ServoPressCommandExecutor
{
    /// <summary>写 1 → 等待 → 写 0（16 位寄存器）。</summary>
    public static async Task PulseRegisterAsync(
        IServoPressTransport transport,
        ushort register,
        int pulseMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        await transport.WriteHoldingRegistersAsync(register, [1], ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(pulseMs, 10, 1000), cancellationToken).ConfigureAwait(false);
        await transport.WriteHoldingRegistersAsync(register, [0], ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 强制触发输出功能位并保持一段时间后写回原值（P5-97..108 写 0x10 = 始终有效）。
    /// 无论正常到时还是中途取消，finally 都以无取消令牌尽力回写原值，避免输出粘滞长鸣。
    /// </summary>
    public static async Task ForceOutputPulseAsync(
        IServoPressTransport transport,
        ushort register,
        ushort forceValue,
        int holdMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ushort[] original = await transport
            .ReadHoldingRegistersAsync(register, 1, ServoPressRequestPriority.High, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await transport.WriteHoldingRegistersAsync(register, [forceValue], ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(holdMs, 100, 60000), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await transport.WriteHoldingRegistersAsync(register, [original[0]], ServoPressRequestPriority.High, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>写单个 16 位寄存器（High 优先级）。</summary>
    public static Task WriteRegisterAsync(
        IServoPressTransport transport,
        ushort register,
        ushort value,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        return transport.WriteHoldingRegistersAsync(register, [value], ServoPressRequestPriority.High, cancellationToken);
    }

    /// <summary>清除报警（F0-00 0x2000）。</summary>
    public static Task ClearAlarmAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.AlarmClearCommand, station.TriggerPulseMs, cancellationToken);

    /// <summary>软件使能（F1-05 0x2105 写 1）。</summary>
    public static Task EnableSoftwareAsync(IServoPressTransport transport, CancellationToken cancellationToken = default)
        => WriteRegisterAsync(transport, ServoPressPlcAddresses.SoftwareEnableCommand, 1, cancellationToken);

    /// <summary>软件断使能（F1-05 写 0；仅 P0-03=2 软件使能模式有效）。</summary>
    public static Task DisableSoftwareAsync(IServoPressTransport transport, CancellationToken cancellationToken = default)
        => WriteRegisterAsync(transport, ServoPressPlcAddresses.SoftwareDisableCommand, 0, cancellationToken);

    /// <summary>复位回原（F3-04 0x2304）。</summary>
    public static Task HomeReturnAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.ResetToOriginSoftware, station.TriggerPulseMs, cancellationToken);

    /// <summary>运行触发（F3-00 0x2300）。</summary>
    public static Task TriggerRunAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.RunTriggerSoftware, station.TriggerPulseMs, cancellationToken);

    /// <summary>暂停（F3-02 0x2302）。</summary>
    public static Task PauseAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.PauseSoftware, station.TriggerPulseMs, cancellationToken);

    /// <summary>急停（F3-03 0x2303；辅助命令，硬件急停始终有效）。</summary>
    public static Task EmergencyStopAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.EmergencyStopSoftware, station.TriggerPulseMs, cancellationToken);

    /// <summary>步序跳转（F3-01 0x2301）。</summary>
    public static Task StepJumpAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.StepJumpSoftware, station.TriggerPulseMs, cancellationToken);

    /// <summary>单步条件触发（F4-00..63 0x2400 + step-1）。</summary>
    public static Task TriggerStepAsync(IServoPressTransport transport, ServoPressStationSection station, int stepNumber, CancellationToken cancellationToken = default)
    {
        ushort register = (ushort)(ServoPressPlcAddresses.SingleStepTriggerBase + Math.Clamp(stepNumber, 1, 64) - 1);
        return PulseRegisterAsync(transport, register, station.TriggerPulseMs, cancellationToken);
    }

    /// <summary>手动点动命令（F3-06 正 / F3-07 反；按下写 1 / 松开写 0）。</summary>
    public static Task JogAsync(IServoPressTransport transport, bool positive, bool active, CancellationToken cancellationToken = default)
    {
        ushort register = positive ? ServoPressPlcAddresses.JogPositiveSoftware : ServoPressPlcAddresses.JogNegativeSoftware;
        return WriteRegisterAsync(transport, register, active ? (ushort)1 : (ushort)0, cancellationToken);
    }

    /// <summary>原点标定（F3-08）。</summary>
    public static Task OriginCalibrationAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.OriginCalibrationSoftware, station.TriggerPulseMs, cancellationToken);

    /// <summary>零漂校正（F3-09）。</summary>
    public static Task ZeroDriftCorrectionAsync(IServoPressTransport transport, ServoPressStationSection station, CancellationToken cancellationToken = default)
        => PulseRegisterAsync(transport, ServoPressPlcAddresses.ZeroDriftCorrectionSoftware, station.TriggerPulseMs, cancellationToken);
}
