namespace AppFramework.Hardware.Android;

/// <summary>
/// 使用 Android 板卡的运行时（如 RightWiper 工位）在硬件热重载重建实例后重绑设备。
/// 由编排层在热重载完成后回调；<paramref name="device"/> 为当前注册表中的同名称实例，
/// 设备被移除或未绑定时为 null。
/// </summary>
public interface IAndroidBoardBinding
{
    void RebindAndroidBoardDevice(IAndroidBoardDevice? device);
}
