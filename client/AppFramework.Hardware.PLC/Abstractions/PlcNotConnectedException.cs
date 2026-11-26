// ============================================================================
//  文件：PlcNotConnectedException.cs
//  说明：PLC 离线快速失败异常。连接层未连接时读写不再进入
//        “HSL 超时 → 链路探测 → 重试”的秒级阻塞路径，而是即时抛出
//        本异常（内部按节流窗口以一次心跳地址读探测链路——HSL 13.x
//        库内自动重连，读成功即链路可用，成功后读写直通）。
//        继承 InvalidOperationException 以兼容既有“读失败”catch 面；
//        状态机可凭类型区分“离线等待链路”与“链路已建立后读超时”，
//        前者不应计入连续失败急停判定，且不得拖慢事件打断/序列号覆盖。
// ============================================================================

namespace AppFramework.Hardware.PLC.Abstractions
{
    /// <summary>
    /// PLC 未连接（离线快速失败）异常。
    /// 由 PLC 客户端在连接层未连接（且节流窗口内已尝试过连接探测失败）时抛出，
    /// 耗时为常数级（无链路超时等待）。
    /// </summary>
    [System.Serializable]
    public class PlcNotConnectedException : InvalidOperationException
    {
        /// <param name="plcName">PLC 设备名称（用于本地化消息 {0}）</param>
        public PlcNotConnectedException(string plcName)
            : base(string.Format(AppFramework.Core.Internationalization.LanguageManager.Instance["EXC_PlcNotConnected"], plcName))
        {
            PlcName = plcName;
        }

        /// <param name="plcName">PLC 设备名称</param>
        /// <param name="innerException">触发本快速失败的底层异常（可空）</param>
        public PlcNotConnectedException(string plcName, Exception? innerException)
            : base(string.Format(AppFramework.Core.Internationalization.LanguageManager.Instance["EXC_PlcNotConnected"], plcName), innerException)
        {
            PlcName = plcName;
        }

        /// <summary>PLC 设备名称</summary>
        public string PlcName { get; }
    }
}
