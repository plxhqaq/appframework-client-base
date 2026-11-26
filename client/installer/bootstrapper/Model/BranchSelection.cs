namespace AppFramework.Installer.Model;

/// <summary>
/// 向导/静默选定并写入 {app}\VersionBranch.json 的「测试家族」（软件分支）：
/// 应用首次启动经 InstallerBranchSelection 种入 VersionBranchSettings，装配期据此裁剪模块/硬件插件。
/// <see cref="ModuleIds"/>/<see cref="HardwareIds"/> 为空 = 不裁剪（全加载），与客户端「空=全加载」语义一致。
/// </summary>
/// <param name="Branch">分支/家族标识（currentBranch，如 hipot/torque/full）</param>
/// <param name="DisplayName">分支显示名（currentBranchDisplayName，离线展示用）</param>
/// <param name="ModuleIds">启用的测试模块 Id（enabledModuleIds；空=全加载）</param>
/// <param name="HardwareIds">启用的硬件插件 TypeId（enabledHardwareIds；空=全加载）</param>
/// <param name="ProductName">对外产品名（productName；快捷方式/ARP/应用标题栏用，不含 AppFramework 前缀）</param>
public sealed record BranchSelection(
    string Branch,
    string DisplayName,
    IReadOnlyList<string> ModuleIds,
    IReadOnlyList<string> HardwareIds,
    string ProductName);
