namespace AppFramework.Module
{
    using AppFramework.Hardware.Abstractions;

    /// <summary>
    /// 可选扩展：硬件实例参数面板需要与压机在线读写（读取压机当前参数/写入并回读）。
    /// 宿主在 Load 后把“按实例名解析当前硬件设备”的委托交给面板；未实现的面板零改动。
    /// </summary>
    public interface IHardwareDeviceAwarePanel
    {
        void BindDeviceResolver(Func<IHardwareDevice?> resolver);
    }
}
