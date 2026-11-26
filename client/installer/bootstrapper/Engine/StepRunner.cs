using System.Diagnostics;
using System.IO;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;

namespace AppFramework.Installer.Engine;

/// <summary>步骤执行失败（驱动返回非成功码 / 载荷缺失等），引擎据此中断并留日志（对齐 .iss 失败即停、不回滚已装驱动）。</summary>
public sealed class InstallStepException : Exception
{
    public InstallStepException(string message) : base(message) { }
}

/// <summary>
/// 驱动/Python/WPS 厂商 exe 执行器：Process.Start + WaitForExit，记退出码。
/// 成功判定：退出码在 successExitCodes 内（缺省视 0 与 3010(ERROR_SUCCESS_REBOOT_REQUIRED) 为成功）。
/// 两种形态：<see cref="StepDef.Manual"/> 为人工拉起向导（驱动与额外安装包的默认策略，必须可见且等完）；
/// 否则按 hideWindow 静默执行（仅用于确实支持并已验证参数化的安装器）。
/// </summary>
public static class StepRunner
{
    public static void RunExe(InstallContext ctx, StepDef step)
    {
        string exePath = PathResolver.ResolveRelativeSource(ctx, step.Exe ?? string.Empty);
        if (!File.Exists(exePath))
            throw new InstallStepException($"未找到安装包：{exePath}（媒体缺失或路径错误）");

        // 人工步骤必须看得见才点得了：hideWindow 对它无效，也不重定向输出（会拦掉厂商向导的交互）。
        bool hide = step.HideWindow && !step.Manual;
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = step.Args ?? string.Empty,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? ctx.WorkDirectory,
            UseShellExecute = false,
            CreateNoWindow = hide,
        };
        if (hide)
        {
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
        }

        if (step.Manual)
        {
            // 无超时等待是有意设计：本步必须停到现场人员点完向导为止，不能把提前退出当成装成功。
            ctx.Logger.Warn($"{step.DisplayName}：已拉起安装向导，该包未验证静默能力，请在弹出的窗口中人工完成（勿关闭本安装程序）。");
            if (ctx.Options.Mode == RunMode.VerySilent)
                ctx.Logger.Warn("  当前为静默运行，但本步仍需人工点击；若无人值守，请改用交互安装或事后手工安装该驱动。");
        }

        ctx.Logger.Info($"执行：{Path.GetFileName(exePath)} {step.Args}");
        using var proc = Process.Start(psi)
            ?? throw new InstallStepException($"无法启动进程：{exePath}");
        string? stdout = hide ? proc.StandardOutput.ReadToEnd() : null;
        proc.WaitForExit();
        int code = proc.ExitCode;

        int[] allowed = step.SuccessExitCodes ?? [0, 3010];
        bool ok = Array.IndexOf(allowed, code) >= 0;
        if (!string.IsNullOrWhiteSpace(stdout))
            ctx.Logger.Info("  输出：" + stdout.Trim());

        if (!ok)
            throw new InstallStepException(step.Manual
                ? $"{step.DisplayName} 失败（exit={code}）——人工向导可能被取消或没点完；完成后重跑安装即可（已装检测会自动跳过已装项）"
                : $"{step.DisplayName} 失败（exit={code}）");

        ctx.Logger.Info($"{step.DisplayName} 完成（exit={code}）");
    }
}
