namespace AppFramework.Service.Login.OperationLog;

/// <summary>
/// 一条操作审计记录（ST-15 / C3）：谁、何时、对什么、做了什么、成没成。
/// 落盘为单行 JSON（jsonl），字段名即序列化键，后续服务端归档沿用同构。
/// </summary>
/// <param name="Time">操作发生时间（含偏移，统一 UTC 记录）。</param>
/// <param name="UserName">操作者用户名（未登录时为空串）。</param>
/// <param name="RoleName">操作者角色名（未登录时为空串）。</param>
/// <param name="IsTemporary">是否单次密钥临时会话（超级管理员）——审计追溯的关键标记。</param>
/// <param name="Action">动作类型。</param>
/// <param name="Target">变更对象（配置名/档案名/库名/下发备份 Id 等）。</param>
/// <param name="Detail">附加描述（旧值摘要/来源/失败明细），绝不写明文口令密钥。</param>
/// <param name="Success">动作是否成功。</param>
/// <param name="Error">失败原因（成功时为 null）。</param>
public sealed record OperationRecord(
    DateTimeOffset Time,
    string UserName,
    string RoleName,
    bool IsTemporary,
    OperationAction Action,
    string Target,
    string? Detail,
    bool Success,
    string? Error);
