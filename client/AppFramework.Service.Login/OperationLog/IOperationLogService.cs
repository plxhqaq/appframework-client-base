namespace AppFramework.Service.Login.OperationLog;

/// <summary>
/// 操作日志服务（ST-15 / C3）：记录当前登录用户所有涉及数据变动的操作，本地留存（在线上报为后续可选项）。
/// 契约刻意保持最小——埋点方只关心“发生了什么事”，身份/时间由实现统一补齐，避免各处漏填或口径不一。
/// </summary>
public interface IOperationLogService
{
    /// <summary>写一条原始记录（调用方自备完整身份上下文时用；一般埋点优先用 <see cref="LogAction"/>）。</summary>
    void Log(OperationRecord record);

    /// <summary>
    /// 以“当前登录用户”为操作者补一条记录：身份与是否临时会话由实现从运行时状态取，调用点只描述动作本身。
    /// 该方法绝不抛异常（落盘在后台队列进行，队列满/磁盘异常只记 AppLogger，不影响业务主流程）。
    /// </summary>
    /// <param name="action">动作类型。</param>
    /// <param name="target">变更对象（配置名/档案名/库名/备份 Id 等）。</param>
    /// <param name="detail">附加描述（不含明文口令密钥）。</param>
    /// <param name="success">是否成功。</param>
    /// <param name="error">失败原因。</param>
    void LogAction(OperationAction action, string target, string? detail = null, bool success = true, string? error = null);
}
