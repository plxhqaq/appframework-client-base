using Platform.Contracts.Apps;
using Platform.Contracts.Permissions;

namespace AppFramework.Communication.Server.Compatibility;

/// <summary>
/// 客户端权限码与 <c>PermissionType</c> 枚举名的映射、以及上报给平台的应用权限清单（M2.1）。
/// <para>
/// 平台 b14 起不再内置 <c>ClientPermissionCatalog</c>：客户端权限的事实源回到本仓，
/// 连接时经 <c>PUT /api/v1/apps/{appKey}/permissions</c> 自助上报，平台校验后托管并自动锁定。
/// 平台权限码（<c>identity.*</c>）只保留在映射表里用于本地 UI 判定，<b>不得</b>写进清单（会被 610 拒绝）。
/// </para>
/// </summary>
public static class ClientPermissionManifestCatalog
{
    // ━━━ 通用操作 ━━━
    public const string ActionSave = "client.action.save";
    public const string ActionDelete = "client.action.delete";
    public const string ActionAdd = "client.action.add";
    public const string ActionReset = "client.action.reset";
    public const string ActionExport = "client.action.export";
    public const string ActionImport = "client.action.import";
    public const string ActionQuery = "client.action.query";

    // ━━━ 功能模块 ━━━
    public const string DeviceDebugOperate = "client.device.debug.operate";
    public const string CounterReset = "client.counter.reset";
    public const string LogClear = "client.log.clear";
    public const string SettingSoftwareEdit = "client.setting.software.edit";
    public const string SettingLoginEdit = "client.setting.login.edit";
    public const string SettingServerPasswordView = "client.setting.serverpassword.view";
    public const string DataHistoryClean = "client.data.history.clean";
    public const string DataTestFilesClean = "client.data.testfiles.clean";
    public const string DataCompact = "client.data.compact";
    public const string AlarmUnlock = "client.alarm.unlock";

    // ━━━ 页面访问（控制侧栏显隐；服务端不据此放行任何数据）━━━
    public const string PageArchive = "client.page.archive";
    public const string PageDeviceDebug = "client.page.devicedebug";
    public const string PageDataStatistics = "client.page.datastatistics";
    public const string PageRecordQuery = "client.page.recordquery";
    public const string PageSoftwareSetting = "client.page.softwaresetting";
    public const string PageConnectionSetting = "client.page.connectionsetting";
    public const string PageHardwareSetting = "client.page.hardwaresetting";
    public const string PageDataManagement = "client.page.datamanagement";
    public const string PageBackup = "client.page.backup";
    public const string PageDocuments = "client.page.documents";
    public const string PageAbout = "client.page.about";

    // ━━━ 客户端接入（服务端以此限制客户端入口）━━━
    public const string StationOperate = "client.station.operate";
    public const string ConfigSync = "client.config.sync";

    private const string GroupAction = "action";
    private const string GroupDevice = "device";
    private const string GroupSetting = "setting";
    private const string GroupData = "data";
    private const string GroupPage = "page";
    private const string GroupStation = "station";

    private const string LabelAction = "通用操作";
    private const string LabelDevice = "设备与报警";
    private const string LabelSetting = "设置";
    private const string LabelData = "数据维护";
    private const string LabelPage = "页面访问";
    private const string LabelStation = "接入控制";

    /// <summary>上报给平台的 30 条客户端自有权限（显示名/说明/分组/排序）。</summary>
    public static IReadOnlyList<AppPermissionDto> Permissions { get; } =
    [
        new(ActionSave, "保存", "保存当前页面或表单", GroupAction, LabelAction, 1000),
        new(ActionDelete, "删除", "删除记录或条目", GroupAction, LabelAction, 1010),
        new(ActionAdd, "新增", "新增记录或条目", GroupAction, LabelAction, 1020),
        new(ActionReset, "重置", "重置当前操作或参数", GroupAction, LabelAction, 1030),
        new(ActionExport, "导出", "导出数据或文件", GroupAction, LabelAction, 1040),
        new(ActionImport, "导入", "导入数据或文件", GroupAction, LabelAction, 1050),
        new(ActionQuery, "查询", "查询历史或记录", GroupAction, LabelAction, 1060),

        new(DeviceDebugOperate, "设备调试操作", "执行设备调试动作", GroupDevice, LabelDevice, 1070),
        new(CounterReset, "计数清零", "清零设备计数器", GroupDevice, LabelDevice, 1080),
        new(LogClear, "日志清除", "清除系统日志", GroupDevice, LabelDevice, 1090),
        new(AlarmUnlock, "报警解锁", "解除报警锁定", GroupDevice, LabelDevice, 1100),

        new(SettingSoftwareEdit, "软件设置编辑", "修改软件设置", GroupSetting, LabelSetting, 1110),
        new(SettingLoginEdit, "登录设置编辑", "修改登录设置", GroupSetting, LabelSetting, 1120),
        new(SettingServerPasswordView, "查看服务器口令", "查看服务器连接口令", GroupSetting, LabelSetting, 1130),

        new(DataHistoryClean, "历史数据清理", "清理历史数据", GroupData, LabelData, 1140),
        new(DataTestFilesClean, "测试文件清理", "清理测试文件", GroupData, LabelData, 1150),
        new(DataCompact, "数据库压缩", "压缩本地数据库", GroupData, LabelData, 1160),

        new(PageArchive, "档案设置", "访问档案设置页", GroupPage, LabelPage, 1170),
        new(PageDeviceDebug, "设备调试", "访问设备调试页", GroupPage, LabelPage, 1180),
        new(PageDataStatistics, "数据统计", "访问数据统计页", GroupPage, LabelPage, 1190),
        new(PageRecordQuery, "记录查询", "访问记录查询页", GroupPage, LabelPage, 1200),
        new(PageSoftwareSetting, "软件设置", "访问软件设置页", GroupPage, LabelPage, 1210),
        new(PageConnectionSetting, "连接设置", "访问连接设置页", GroupPage, LabelPage, 1220),
        new(PageHardwareSetting, "硬件设置", "访问硬件设置页", GroupPage, LabelPage, 1230),
        new(PageDataManagement, "数据管理", "访问数据管理页", GroupPage, LabelPage, 1240),
        new(PageBackup, "备份设置", "访问备份设置页", GroupPage, LabelPage, 1250),
        new(PageDocuments, "文档", "访问文档页", GroupPage, LabelPage, 1260),
        new(PageAbout, "关于", "访问关于页", GroupPage, LabelPage, 1270),

        new(StationOperate, "工位操作", "工位运行与操作", GroupStation, LabelStation, 1280),
        new(ConfigSync, "配置同步", "同步服务端配置", GroupStation, LabelStation, 1290),
    ];

    /// <summary>
    /// 内置三个角色的快速授权预设：平台管理台在建角色时一键带入。
    /// 只能引用 <see cref="Permissions"/> 里声明的客户端码（含 <c>identity.*</c> 会被平台判非法）。
    /// </summary>
    public static IReadOnlyList<AppPermissionPresetDto> Presets { get; } =
    [
        new(
            "admin",
            "管理员",
            "客户端全部功能权限",
            [.. Permissions.Select(static p => p.Code)],
            10),
        new(
            "engineer",
            "工程师",
            "除登录设置编辑外的客户端功能权限",
            [.. Permissions.Where(static p => p.Code != SettingLoginEdit).Select(static p => p.Code)],
            20),
        new(
            "operator",
            "操作员",
            "仅首页复位与报警解除，不含设备调试",
            [ActionReset, AlarmUnlock],
            30),
    ];

    /// <summary>生成整表替换请求（平台首次上传成功后自动锁定）。</summary>
    public static ReplaceAppPermissionsRequest BuildReplaceRequest() => new(Permissions, Presets);

    /// <summary>
    /// 客户端 <c>PermissionType</c> 枚举成员的完整清单（跨仓库契约）。
    /// 测试断言本表与 <see cref="TypeToCode"/> 键集完全一致。
    /// </summary>
    public static IReadOnlyList<string> ExpectedPermissionTypeNames { get; } =
    [
        "SaveButton",
        "DeleteButton",
        "AddNewButton",
        "ResetButton",
        "ExportButton",
        "ImportButton",
        "QueryButton",
        "AddNewUser",
        "EditUser",
        "DeleteUser",
        "AddNewRole",
        "EditRole",
        "DeleteRole",
        "ResetPassword",
        "DeviceDebugOperate",
        "ResetCounter",
        "ClearSystemLog",
        "EditSoftwareSetting",
        "CleanHistoryData",
        "CleanTestDataFiles",
        "CompactDatabase",
        "EditLoginSetting",
        "ViewServerPassword",
        "ViewArchiveSetting",
        "ViewDeviceDebug",
        "ViewDataStatistics",
        "ViewRecordQuery",
        "ViewSoftwareSetting",
        "ViewConnectionSetting",
        "ViewHardwareSetting",
        "ViewDataManagement",
        "ViewBackupSetting",
        "ViewDocuments",
        "ViewAbout",
        "UnlockAlarmDialog",
    ];

    /// <summary>
    /// 客户端 <c>PermissionType</c> 成员名 → 权限码。键与枚举成员逐字一致（区分大小写）。
    /// 用户/角色管理复用平台 <c>identity.*</c> 码，仅用于本地 UI 判定。
    /// </summary>
    public static IReadOnlyDictionary<string, string> TypeToCode { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SaveButton"] = ActionSave,
            ["DeleteButton"] = ActionDelete,
            ["AddNewButton"] = ActionAdd,
            ["ResetButton"] = ActionReset,
            ["ExportButton"] = ActionExport,
            ["ImportButton"] = ActionImport,
            ["QueryButton"] = ActionQuery,

            ["AddNewUser"] = PermissionCatalog.IdentityUserManage,
            ["EditUser"] = PermissionCatalog.IdentityUserManage,
            ["DeleteUser"] = PermissionCatalog.IdentityUserManage,
            ["AddNewRole"] = PermissionCatalog.IdentityRoleManage,
            ["EditRole"] = PermissionCatalog.IdentityRoleManage,
            ["DeleteRole"] = PermissionCatalog.IdentityRoleManage,
            ["ResetPassword"] = PermissionCatalog.IdentityUserPasswordReset,

            ["DeviceDebugOperate"] = DeviceDebugOperate,
            ["ResetCounter"] = CounterReset,
            ["ClearSystemLog"] = LogClear,
            ["EditSoftwareSetting"] = SettingSoftwareEdit,
            ["EditLoginSetting"] = SettingLoginEdit,
            ["ViewServerPassword"] = SettingServerPasswordView,
            ["CleanHistoryData"] = DataHistoryClean,
            ["CleanTestDataFiles"] = DataTestFilesClean,
            ["CompactDatabase"] = DataCompact,
            ["UnlockAlarmDialog"] = AlarmUnlock,

            ["ViewArchiveSetting"] = PageArchive,
            ["ViewDeviceDebug"] = PageDeviceDebug,
            ["ViewDataStatistics"] = PageDataStatistics,
            ["ViewRecordQuery"] = PageRecordQuery,
            ["ViewSoftwareSetting"] = PageSoftwareSetting,
            ["ViewConnectionSetting"] = PageConnectionSetting,
            ["ViewHardwareSetting"] = PageHardwareSetting,
            ["ViewDataManagement"] = PageDataManagement,
            ["ViewBackupSetting"] = PageBackup,
            ["ViewDocuments"] = PageDocuments,
            ["ViewAbout"] = PageAbout,
        };

    /// <summary>反向索引：权限码 → 客户端枚举成员名（可能多个）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> CodeToTypes { get; } =
        TypeToCode
            .GroupBy(static kv => kv.Value, StringComparer.Ordinal)
            .ToDictionary(
                static g => g.Key,
                static g => (IReadOnlyList<string>)[.. g.Select(static kv => kv.Key).OrderBy(static n => n, StringComparer.Ordinal)],
                StringComparer.Ordinal);

    /// <summary>把客户端 <c>PermissionType</c> 成员名翻译为权限码；未登记返回 <c>null</c>。</summary>
    public static string? ToPermissionCode(string? permissionTypeName) =>
        permissionTypeName is not null && TypeToCode.TryGetValue(permissionTypeName, out string? code) ? code : null;

    /// <summary>判断已授予权限码集合是否满足某客户端枚举成员（自动处理通配符）。</summary>
    public static bool Allows(IReadOnlySet<string>? grantedCodes, string permissionTypeName)
    {
        if (grantedCodes is null || grantedCodes.Count == 0)
        {
            return false;
        }

        if (grantedCodes.Contains(PermissionCatalog.Wildcard))
        {
            return true;
        }

        string? code = ToPermissionCode(permissionTypeName);
        return code is not null && grantedCodes.Contains(code);
    }
}
