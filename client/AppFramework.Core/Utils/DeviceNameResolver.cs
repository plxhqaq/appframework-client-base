namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 上报道文的设备名称取值口径（唯一实现）。
    /// <para>
    /// 设备名称由各接口配置自己持有（MES / IoT / 数采各一份），统一规则：
    /// 配置了就用配置值（两端空白已剔除），未配置回退 <see cref="Environment.MachineName"/>。
    /// 为什么收敛成一个方法：早年各通道各自兜底，出现过空 DEVICENO、借用工位名等不一致，
    /// 现场排查时无法判断“名字到底从哪来”。
    /// </para>
    /// </summary>
    public static class DeviceNameResolver
    {
        /// <summary>解析实际写入报文的设备名称。</summary>
        /// <param name="configured">接口配置里的设备名称，可为空</param>
        public static string Resolve(string? configured)
        {
            return string.IsNullOrWhiteSpace(configured) ? Environment.MachineName : configured.Trim();
        }
    }
}
