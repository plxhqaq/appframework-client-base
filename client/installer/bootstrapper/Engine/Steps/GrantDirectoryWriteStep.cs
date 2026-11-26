using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;

namespace AppFramework.Installer.Engine.Steps;

/// <summary>
/// GrantDirectoryWrite：把 <c>{app}\Data</c> 与 <c>{app}\Temp</c> 授权给本机所有普通用户（BuiltinUsers / Modify，含继承），
/// 解决「装在 Program Files、主程序非管理员运行时无法写数据/临时目录」的既有隐患。
/// <para>
/// Data 下先按统一布局建好子目录（Database/History/Payload/Profiles/Logs/Resources/PythonScripts），
/// 再对 Data 根一次性授权（ContainerInherit|ObjectInherit → 自动继承到子目录与后续新建项）；
/// Temp 只建根目录并授权（缓存/下载/备份暂存的子目录由应用按需创建）。
/// 失败仅告警不中断安装：应用启动时会做写探测并提示现场以管理员运行或手工授权。
/// </para>
/// </summary>
public sealed class GrantDirectoryWriteStep : IInstallStep
{
    public string HandlesType => "GrantDirectoryWrite";

    private static readonly string[] DefaultTargets =
        ["{app}\\Data", "{app}\\Temp"];

    /// <summary>与客户端 AppPathPlaceholder 统一布局一致，安装时即建好，避免首启因权限建目录失败。</summary>
    private static readonly string[] DataSubDirectories =
    [
        InstallerConstants.DatabaseDirName,
        InstallerConstants.HistoryDirName,
        InstallerConstants.PayloadDirName,
        InstallerConstants.ProfilesDirName,
        InstallerConstants.LogsDirName,
        InstallerConstants.ResourcesDirName,
        InstallerConstants.PythonScriptsDirName,
    ];

    public void Execute(InstallContext ctx, StepDef step)
    {
        string[] targets = step.Targets is { Length: > 0 } ? step.Targets : DefaultTargets;
        string dataRoot = Path.Combine(ctx.InstallDirectory, InstallerConstants.DataDirName);

        foreach (string rawTarget in targets)
        {
            string directory = PathResolver.ResolveToken(ctx, rawTarget);
            try
            {
                Directory.CreateDirectory(directory);
                if (IsSameDirectory(directory, dataRoot))
                {
                    foreach (string sub in DataSubDirectories)
                        Directory.CreateDirectory(Path.Combine(directory, sub));
                }

                GrantBuiltinUsersModify(directory);
                ctx.Logger.Info($"{step.DisplayName}：已授予普通用户修改权限 {directory}（继承到子目录）。");
            }
            catch (Exception ex)
            {
                // 无管理员权限/非 NTFS 等情况下授权失败不阻断安装，由应用启动自检提示现场处理
                ctx.Logger.Warn($"授予目录写权限失败（请以管理员安装或手工授权）：{directory} :: {ex.Message}");
            }
        }
    }

    /// <summary>比较两个目录是否同一路径（忽略大小写与结尾分隔符）。</summary>
    private static bool IsSameDirectory(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static void GrantBuiltinUsersModify(string directory)
    {
        var info = new DirectoryInfo(directory);
        DirectorySecurity security = info.GetAccessControl();

        var rule = new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow);

        security.AddAccessRule(rule);
        info.SetAccessControl(security);
    }
}
