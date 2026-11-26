using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 版本分支与裁剪配置（ST-12 / architecture §11）：当前分支 + 该分支启用的模块/硬件集合。
    /// <para>
    /// 迁移 M5 起分支即平台版本渠道键（<c>ChannelKey</c>），由安装包固化、应用内不提供切换；
    /// 检查更新把它作为 <c>channelKey</c> 上报，服务端按渠道定位已发布产物。
    /// 用户换分支 = 用对应 family 安装包重装。
    /// </para>
    /// 语义约定：<see cref="EnabledModuleIds"/> / <see cref="EnabledHardwareIds"/> 为<b>空 = 全加载</b>
    /// （未切换过分支的机器保持既有行为，绝不因本配置缺失而少装模块）；非空 = 只加载集合内的 Id。
    /// 模块 Id 取 <c>ITestModuleDescriptor.ModuleId</c>，硬件 Id 取插件描述符 <c>TypeId</c>（见 <see cref="HardwareDeviceTypes"/>）。
    /// </summary>
    [ConfigFile("VersionBranch")]
    public class VersionBranchSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>默认分支名（未切换分支时的本地标识，服务端无对应分支时仅用于展示）。</summary>
        public const string DefaultBranchName = "default";

        /// <summary>当前分支名（状态栏应用信息卡片与分支页高亮用）。</summary>
        public string CurrentBranch { get; set; } = DefaultBranchName;

        /// <summary>当前分支显示名（分支列表返回时一并落本地，离线也能显示）。</summary>
        public string CurrentBranchDisplayName { get; set; } = DefaultBranchName;

        /// <summary>启用的测试模块 Id 集合；空 = 全加载。</summary>
        public string[] EnabledModuleIds { get; set; } = [];

        /// <summary>启用的硬件类型 Id 集合；空 = 全加载。</summary>
        public string[] EnabledHardwareIds { get; set; } = [];

        /// <summary>启用集合是否参与裁剪（空集合 = 不裁剪，全加载）。</summary>
        public bool HasModuleFilter => EnabledModuleIds.Length > 0;

        /// <summary>启用集合是否参与裁剪（空集合 = 不裁剪，全加载）。</summary>
        public bool HasHardwareFilter => EnabledHardwareIds.Length > 0;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
