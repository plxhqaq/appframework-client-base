using System.Diagnostics;
using System.IO;
using AppFramework.Installer.Model;
using Microsoft.Win32;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 旧 Inno Setup 装机的一次性迁移（阶段 4 风险项 R4）。
/// Inno 以 AppId + "_is1" 为卸载键登记（本安装器键名是 AppFramework_&lt;guid&gt;，二者不同）。
/// 首装/升级前若发现旧 Inno 键，先静默调其卸载器清掉旧登记，再写我们自己的键，
/// 避免控制面板出现两条 AppFramework / 互相识别不到。找不到卸载器则仅告警。
/// </summary>
public static class InnoMigration
{
    // .iss AppId={{7C2E9A15-...} → Inno 卸载键：Uninstall\{7C2E9A15-...}_is1
    private const string LegacyInnoSubKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{7C2E9A15-4B7D-4F0A-9C6E-1D3A5B7E9F02}_is1";

    public static void SilentUninstallLegacy(InstallContext ctx)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(LegacyInnoSubKey);
            if (key is null)
                return; // 无旧 Inno 装机

            string? uninstallString = key.GetValue("UninstallString") as string;
            if (string.IsNullOrWhiteSpace(uninstallString))
            {
                ctx.Logger.Warn("检测到旧 Inno 卸载登记但无 UninstallString，跳过自动迁移（可能残留旧条目）。");
                return;
            }

            var (file, _) = ParseCommand(uninstallString!);
            if (!File.Exists(file))
            {
                ctx.Logger.Warn($"旧 Inno 卸载器不存在：{file}，跳过自动迁移。");
                return;
            }

            ctx.Logger.Info("检测到旧 Inno 装机，静默卸载旧登记后再写新登记…");
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = "/SILENT /NORESTART /SUPPRESSMSGBOXES",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(60_000);
            ctx.Logger.Info($"旧 Inno 卸载器退出码：{proc?.ExitCode ?? -1}");
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"旧 Inno 迁移失败（不阻断本次安装）：{ex.Message}");
        }
    }

    /// <summary>拆解 "C:\path\unins000.exe" /SILENT 形式命令串。internal 以便 G2-12 测试工程访问。</summary>
    internal static (string file, string args) ParseCommand(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith("\"", StringComparison.Ordinal))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0)
                return (cmd.Substring(1, end - 1), cmd.Substring(Math.Min(end + 1, cmd.Length)).Trim());
        }
        int space = cmd.IndexOf(' ');
        return space < 0 ? (cmd, string.Empty) : (cmd.Substring(0, space), cmd.Substring(space + 1));
    }
}
