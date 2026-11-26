namespace AppFramework.Module
{
    /// <summary>
    /// 工位错误上报事件参数：状态机产生 <c>ErrorMessage</c>（超量程急停、去/回程超时、PLC 读取失败、
    /// 清零/校验失败等）时，由模块实现经 <see cref="IStationRuntime.ErrorReported"/> 抛出，供组合根桥接到居中弹窗。
    ///
    /// 【层级约定】本类型只承载"哪台工位、报什么、是否需解锁"的事实，不含任何 UI 依赖，
    /// 故放在 Module 抽象层（Core/Hardware/Module/Orchestration/Service 均不得引用 AppFramework.UI）。
    /// </summary>
    public sealed class StationErrorEventArgs : EventArgs
    {
        public StationErrorEventArgs(string stationName, int stationNumber, string message, bool requiresUnlock)
        {
            StationName = stationName;
            StationNumber = stationNumber;
            Message = message;
            RequiresUnlock = requiresUnlock;
        }

        /// <summary>工位名称（弹窗标题与去重键的一部分）</summary>
        public string StationName { get; }

        /// <summary>工位序号</summary>
        public int StationNumber { get; }

        /// <summary>错误消息（模块侧已本地化文本）</summary>
        public string Message { get; }

        /// <summary>是否需要权限解锁（对应老程序 isrequiredpwd；最终是否弹解锁由软件设置一处开关决定）</summary>
        public bool RequiresUnlock { get; }
    }
}
