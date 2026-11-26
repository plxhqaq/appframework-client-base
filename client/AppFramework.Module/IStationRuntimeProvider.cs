namespace AppFramework.Module
{
    /// <summary>
    /// 工位运行时枚举抽象。供模块自有页面（如设备调试页）在**不依赖编排层**的前提下：
    /// 列举各工位运行时、订阅装配完成事件、刷新运行时通道换算表。
    /// 由编排层的工位编排服务实现（复用其已有的工位运行时字典、装配完成事件与换算表刷新），
    /// 使模块页仅消费 <see cref="AppFramework.Module"/> 抽象而非 <c>IStationOrchestrator</c>。
    /// </summary>
    public interface IStationRuntimeProvider
    {
        /// <summary>已装配的工位运行时集合（装配完成前为空）</summary>
        IReadOnlyList<IStationRuntime> Runtimes { get; }

        /// <summary>按工位名称获取运行时（不存在或未初始化返回 null）</summary>
        IStationRuntime? GetRuntime(string stationName);

        /// <summary>
        /// 工位装配完成时触发（后台线程，UI 消费方需自行调度线程）。
        /// 初始化失败时同样触发（此时 <see cref="Runtimes"/> 可能为空集）。
        /// </summary>
        event EventHandler? RuntimesInitialized;

        /// <summary>刷新运行时通道换算表（换算系数/软件清零值提交后调用）</summary>
        void RefreshChannelScaling();
    }
}
