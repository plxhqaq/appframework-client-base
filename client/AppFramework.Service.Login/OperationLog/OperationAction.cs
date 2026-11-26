namespace AppFramework.Service.Login.OperationLog;

/// <summary>
/// 被审计的操作类型（ST-15 / 需求 C3）：凡“涉及数据变动”的动作都应归入其一。
/// 新增动作时在此追加，避免各处裸写字符串导致口径漂移。
/// </summary>
public enum OperationAction
{
    /// <summary>写配置（ConfigManager 保存/Set）。</summary>
    ConfigWrite = 0,

    /// <summary>保存测试档案。</summary>
    ProfileSave = 1,

    /// <summary>删除测试档案。</summary>
    ProfileDelete = 2,

    /// <summary>导入测试档案（服务端下发或本地文件）。</summary>
    ProfileImport = 3,

    /// <summary>清理数据库等数据维护动作。</summary>
    DbClean = 4,

    /// <summary>应用服务端下发的配置/档案备份（ST-13）。</summary>
    ConfigPushApply = 5,

    /// <summary>单次密钥登录（临时超级管理员会话）。</summary>
    SingleLogin = 6,

    /// <summary>普通登录（用户名密码/无密码）。</summary>
    Login = 7,

    /// <summary>注销（含到期自动登出）。</summary>
    Logout = 8,
}
