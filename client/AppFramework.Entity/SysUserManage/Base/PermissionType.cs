using System.ComponentModel;

namespace AppFramework.Entity.SysUserManage.Base
{
    public enum PermissionType
    {
        // 数值保持历史编号（空号来自已删除的废弃权限），避免既有数据库中的角色权限数据错位

        // ━━━ 通用操作权限（跨页面复用）━━━

        [Description("使用保存按钮")]
        SaveButton = 0,
        [Description("使用删除按钮")]
        DeleteButton = 1,
        [Description("使用添加按钮")]
        AddNewButton = 2,
        [Description("使用重置按钮")]
        ResetButton = 4,
        [Description("使用导出按钮")]
        ExportButton = 5,
        [Description("使用导入按钮")]
        ImportButton = 6,
        [Description("使用查询按钮")]
        QueryButton = 7,

        // ━━━ 用户管理权限 ━━━

        [Description("添加新用户")]
        AddNewUser = 13,
        [Description("编辑用户")]
        EditUser = 14,
        [Description("删除用户")]
        DeleteUser = 15,

        // ━━━ 角色管理权限 ━━━

        [Description("添加新角色")]
        AddNewRole = 16,
        [Description("编辑角色")]
        EditRole = 17,
        [Description("删除角色")]
        DeleteRole = 18,
        [Description("重置密码")]
        ResetPassword = 19,

        // ━━━ 功能模块权限 ━━━

        [Description("设备调试操作")]
        DeviceDebugOperate = 20,
        [Description("重置统计计数器")]
        ResetCounter = 21,
        [Description("清除系统日志")]
        ClearSystemLog = 22,
        [Description("编辑软件设置")]
        EditSoftwareSetting = 23,
        [Description("清理历史数据")]
        CleanHistoryData = 24,
        [Description("清理测试数据文件")]
        CleanTestDataFiles = 25,
        [Description("压缩数据库")]
        CompactDatabase = 26,
        [Description("编辑登录设置")]
        EditLoginSetting = 36,
        [Description("查看服务器连接密码")]
        ViewServerPassword = 37,

        // ━━━ 页面访问权限（控制侧栏菜单显隐，首页/设备总览不受控）━━━

        [Description("访问档案设置页")]
        ViewArchiveSetting = 27,
        [Description("访问设备调试页")]
        ViewDeviceDebug = 28,
        [Description("访问数据统计页")]
        ViewDataStatistics = 29,
        [Description("访问记录查询页")]
        ViewRecordQuery = 30,
        [Description("访问软件设置页")]
        ViewSoftwareSetting = 31,
        [Description("访问连接设置页")]
        ViewConnectionSetting = 32,
        [Description("访问硬件设置页")]
        ViewHardwareSetting = 33,
        [Description("访问数据管理页")]
        ViewDataManagement = 34,
        // 备份服务/文档/关于原先借用 ViewConnectionSetting（查看连接设置）的判据，
        // 导致三个页面的显隐不能单独控制；现各自独立成权限，与页面一一对应。
        [Description("访问备份服务页")]
        ViewBackupSetting = 38,
        [Description("访问文档页")]
        ViewDocuments = 39,
        [Description("访问关于页")]
        ViewAbout = 40,

        // ━━━ 报警弹窗操作权限 ━━━

        [Description("解锁报警弹窗")]
        UnlockAlarmDialog = 35,
    }
}
