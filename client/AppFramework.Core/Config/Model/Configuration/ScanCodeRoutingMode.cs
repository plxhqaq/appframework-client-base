
namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 扫码取码方式（多工位共用扫码枪时的条码路由策略）
    /// </summary>
    public enum ScanCodeRoutingMode
    {
        /// <summary>
        /// 工位识别码切换：先扫工位识别码切换该枪目标工位，后续条码投递到目标工位
        /// </summary>
        IdentifySwitch,

        /// <summary>
        /// 空闲抢占：条码投递到首个空闲候选工位（状态机原子取码，防止一次扫码多次启动）
        /// </summary>
        FirstIdle
    }
}
