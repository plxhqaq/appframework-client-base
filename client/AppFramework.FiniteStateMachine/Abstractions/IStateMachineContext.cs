namespace AppFramework.FiniteStateMachine.Abstractions
{
    /// <summary>
    /// 状态机上下文接口。
    /// 提供状态与转换共享的运行环境：所属工位、当前状态与参数字典。
    /// </summary>
    public interface IStateMachineContext
    {
        /// <summary>
        /// 所属工位（状态机）名称
        /// </summary>
        string StationName { get; }

        /// <summary>
        /// 当前状态名称。未启动时为空字符串
        /// </summary>
        string CurrentState { get; }

        /// <summary>
        /// 参数字典。线程安全，可跨状态共享数据
        /// </summary>
        IDictionary<string, object> Parameters { get; }

        /// <summary>
        /// 按键读取参数并尝试转换为 <typeparamref name="T"/>
        /// </summary>
        /// <typeparam name="T">目标类型</typeparam>
        /// <param name="key">参数键</param>
        /// <returns>参数值；不存在或类型不匹配时返回 default</returns>
        T? GetParameter<T>(string key);

        /// <summary>
        /// 设置参数。键已存在时覆盖
        /// </summary>
        /// <param name="key">参数键</param>
        /// <param name="value">参数值</param>
        void SetParameter(string key, object value);

        /// <summary>
        /// 状态机运行期取消令牌。停止状态机时触发
        /// </summary>
        CancellationToken CancellationToken { get; }
    }
}
