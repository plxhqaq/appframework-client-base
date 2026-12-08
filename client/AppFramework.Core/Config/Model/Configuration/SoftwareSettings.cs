using System.Globalization;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model.Base;

namespace AppFramework.Core.Config.Model.Configuration
{
    [ConfigFile("SoftwareSettings")]
    public class SoftwareSettings : IConfigItem
    {
        /// <summary>配置结构版本号（新增字段时递增，加载时据此走迁移链）</summary>
        public int Version { get; set; } = 1;

        [ConfigRange(100, 100000)]
        public int MaxLogEntries { get; set; } = 1000;

        public bool IsAutoStart { get; set; } = false;

        public AppCloseEventType CloseEvent { get; set; } = AppCloseEventType.ShowCloseConfirmation;

        public CultureInfo Culture { get; set; } = new CultureInfo("zh-CN");

        public ThemeTypes Theme { get; set; } = ThemeTypes.BlueLight;

        /// <summary>测试数据实时存盘根目录（默认 %APPROOT%\Data\Payload；占位符在运行时展开，用户可改为绝对路径）</summary>
        public string SaveFilePath { get; set; } =
            Utils.AppPathPlaceholder.AppRootToken + "\\" + Utils.AppPathPlaceholder.DataRootDirectoryName + "\\" + Utils.AppPathPlaceholder.PayloadDirectoryName;

        /// <summary>测试数据实时存盘（开启后测试结束按数据持久化节点输出写入保存路径；关闭仅写数据库）。
        /// 默认关闭：现场日产量大（≈3000/天）时，实时存盘的曲线 CSV / 合成 Excel 会显著抬高每轮测试落盘体积、
        /// 缩短磁盘可支撑的历史存储期限；默认只保留数据库侧已 GZip 压缩的 payload，需要看盘上文件时再由用户在软件设置页手动开启。</summary>
        public bool EnableRealtimeSave { get; set; } = false;

        /// <summary>界面字体大小百分比（50%-500%，默认100%）</summary>
        [ConfigRange(50, 500)]
        public double FontSizePercentage { get; set; } = 100;

        /// <summary>校正有效期天数（数据校正节点超过该天数未重新校正时提示过期；默认 30 天）</summary>
        [ConfigRange(1, 3650)]
        public int CorrectionValidDays { get; set; } = 30;

        /// <summary>Python 解释器路径（python.exe 绝对路径；为空时拐点梯度分离回退 Otsu，配置后走 GMM 对齐老程序）</summary>
        public string PythonPath { get; set; } = string.Empty;

        /// <summary>应用内提示通道（默认自建顶部轻提示；可切回 HandyControl 的 Growl，保存即生效）</summary>
        public AppMessageChannelKind MessageChannel { get; set; } = AppMessageChannelKind.TopToast;

        /// <summary>动画效果（默认开启；关闭后过渡动画时长归零、界面直接呈现终态，供低配机型提升流畅度；功能指示如加载圈/进度不受影响）</summary>
        public bool EnableAnimations { get; set; } = true;

        /// <summary>启用报警权限解锁弹窗（软件设置页开关；开启后状态机居中报警弹窗需拥有"解锁报警弹窗"权限的账号密码才能关闭；默认关闭，关闭即退化为普通居中确认）</summary>
        public bool EnableUnlockDialogOnAlarm { get; set; } = false;

        /// <summary>启用调试操作权限解锁弹窗（软件设置页开关；开启后设备调试页的点动/轴复位/报警复位/模式屏蔽切换/零点设置等危险操作执行前需解锁校验，统管全站所有调试解锁弹窗——统一在 UI 层 NotificationManager.OperationUnlock 入口实时读取；默认开启）</summary>
        public bool EnableUnlockDialogOnOperation { get; set; } = true;

        /// <summary>操作解锁免弹宽限秒数（解锁成功后该时间窗内同工位同类操作不再弹窗；默认 10 秒，0 = 每次都弹）</summary>
        [ConfigRange(0, 3600)]
        public int OperationUnlockGraceSeconds { get; set; } = 10;

        /// <summary>磁盘剩余空间告警阈值（MB），历史库所在盘可用空间低于此值时弹出告警；默认 2048MB，0 = 不监控</summary>
        [ConfigRange(0, 1048576)]
        public int DiskWarningThresholdMB { get; set; } = 2048;

        /// <summary>历史数据保留天数（0 = 永不自动删除，>0 = 保留天数）</summary>
        [ConfigRange(0, 36500)]
        public int HistoryRetentionDays { get; set; } = 0;

        /// <summary>操作日志保留天数（0 = 永不自动删除，>0 = 保留天数）</summary>
        [ConfigRange(0, 36500)]
        public int OperationLogRetentionDays { get; set; } = 0;

        /// <summary>启用后台自动清理历史数据（默认关闭；K3 约束：默认不自动删除任何数据）</summary>
        public bool EnableAutoCleanup { get; set; } = false;

        /// <summary>自动清理模式（Suggest = 建议+待人工确认；Auto = 低峰期自动执行）</summary>
        public AutoCleanupMode AutoCleanupMode { get; set; } = AutoCleanupMode.Suggest;

        /// <summary>测试结果上传功能总开关（false=全部通道不上传，即使各通道 Enabled=true；默认关闭）</summary>
        public bool EnableResultUpload { get; set; } = false;

        /// <summary>启用重测限制闸口（扫码校验阶段：本地码规则通过后、在线校验之前判定；默认关闭）</summary>
        public bool EnableRetestLimit { get; set; } = false;

        /// <summary>重测限制次数（从 1 开始；窗口内已达该次数即拒绝启动测试）</summary>
        [ConfigRange(1, 9999)]
        public int RetestLimitCount { get; set; } = 1;

        /// <summary>重测限制时间窗（小时；最小 1 小时、最大 1 年，默认 1 天）</summary>
        [ConfigRange(1, 8760)]
        public int RetestLimitHours { get; set; } = 24;

        /// <summary>重测限制模式（全部重测 / 仅合格重测 / 仅不合格重测 / 最新不合格重测）</summary>
        public RetestLimitMode RetestLimitMode { get; set; } = RetestLimitMode.All;

        /// <summary>待机轮询间隔毫秒（G5-6：后台轮询各工位空闲状态的时间片；默认 100ms，与改造前常量一致；有效范围 [20, 5000]）</summary>
        [ConfigRange(20, 5000)]
        public int StandbyPollIntervalMs { get; set; } = 100;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
