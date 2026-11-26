using System.Diagnostics;

namespace AppFramework.Updater.Engine;

/// <summary>更新器主编排：等待本体退出 → 读清单 → 预校验 → 换文件 → 无论成败都拉起应用 → 成功清暂存。</summary>
/// <remarks>返回 <see cref="UpdaterRunResult"/>（带日志路径与失败原因）：失败时提示窗要留在屏幕上等操作者确认，那些信息得能呈现。</remarks>
internal static class UpdaterEngine
{
    /// <summary>本次等待本体退出的上限（本体延时优雅退出，窗口很短）。</summary>
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(60);

    public static UpdaterRunResult Run(UpdaterOptions options, IProgress<UpdaterProgress>? progress = null)
    {
        // 进度上报统一入口：null 时静默（无 UI，如单测/脚本调用）。
        void Report(int percent, string message)
        {
            if (percent < 0) { percent = 0; }
            else if (percent > 100) { percent = 100; }
            progress?.Report(new UpdaterProgress(percent, message));
        }

        string tempDir = Path.Combine(options.TargetDir, UpdaterConstants.TempDirName);
        string logPath = Path.Combine(
            tempDir, UpdaterConstants.LogFilePrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
        using UpdateLogger log = UpdateLogger.Create(logPath);
        log.Info($"更新器启动：target={options.TargetDir} staged={options.StagedDir} pid={options.WaitPid} branch={options.Branch ?? "full"}");

        Report(0, "正在准备更新…");

        UpdateManifestInfo manifest;
        try
        {
            manifest = ManifestLoader.Load(options.ManifestPath);
        }
        catch (Exception ex)
        {
            log.Error($"清单读取失败：{ex.Message}");
            Report(0, "更新清单读取失败，已取消");
            RestartApp(options, log);
            return new UpdaterRunResult(UpdaterConstants.ExitInvalid, logPath, $"更新清单读取失败：{ex.Message}");
        }

        string version = manifest.Version;
        string rollbackDir = options.RollbackDir
            ?? Path.Combine(tempDir, UpdaterConstants.BackupDirName, version);

        Report(2, "正在等待应用关闭…");
        if (!AppInstanceWaiter.WaitForExit(options.WaitPid, options.Branch, ExitTimeout))
        {
            log.Warn("等待本体退出超时，仍尝试继续（文件可能被占用，换文件将重试/回滚）");
        }

        Report(5, "正在校验更新文件…");
        SwapOutcome preverify = FileSwapper.Preverify(manifest, options.TargetDir, options.StagedDir);
        if (!preverify.Success)
        {
            log.Error($"预校验失败：{preverify.Message}（未改动目标，交由本体重试或回退全量）");
            Report(5, "更新文件校验未通过，已取消");
            RestartApp(options, log);
            return new UpdaterRunResult(UpdaterConstants.ExitInvalid, logPath, $"更新文件校验未通过：{preverify.Message}");
        }

        string[] deleteList = ManifestLoader.LoadDeleteList(
            Path.Combine(options.StagedDir, UpdaterConstants.DeleteListFileName));

        // 换文件阶段映射到 8%~88% 区间：逐文件回调换算整体百分比并附当前计数，让提示窗进度条平滑推进。
        int swapTotal = manifest.Entries.Length + deleteList.Length;
        void OnFileProgress(int done, int tot)
        {
            int pct = tot <= 0 ? 88 : 8 + (int)(80.0 * done / tot);
            Report(pct, $"正在应用更新文件…（{done}/{tot}）");
        }

        SwapOutcome apply = FileSwapper.Apply(
            manifest, deleteList, options.StagedDir, options.TargetDir, rollbackDir, log,
            fileProgress: swapTotal > 0 ? OnFileProgress : null);
        if (!apply.Success)
        {
            log.Error($"换文件失败：{apply.Message}（已回滚到原状，拉起旧版应用）");
            Report(88, "更新失败，正在恢复旧版本…");
            RestartApp(options, log);
            return new UpdaterRunResult(
                apply.RolledBack ? UpdaterConstants.ExitRolledBack : UpdaterConstants.ExitInvalid,
                logPath,
                apply.Message);
        }

        Report(92, "正在完成并启动应用…");
        TryDeleteDir(options.StagedDir, log);
        log.Info($"更新成功（{manifest.Branch} {version}），拉起应用");
        RestartApp(options, log);
        Report(100, "更新完成");
        return new UpdaterRunResult(UpdaterConstants.ExitSuccess, logPath, null);
    }

    /// <summary>拉起主程序（<c>UseShellExecute=true</c>，独立进程，不随更新器退出）。无论更新成败都调用，绝不把机器留在无应用状态。</summary>
    private static void RestartApp(UpdaterOptions options, UpdateLogger log)
    {
        try
        {
            if (!File.Exists(options.ExePath))
            {
                log.Error($"找不到主程序，无法重启：{options.ExePath}");
                return;
            }
            Process.Start(new ProcessStartInfo(options.ExePath)
            {
                UseShellExecute = true,
                WorkingDirectory = options.TargetDir,
            });
        }
        catch (Exception ex)
        {
            log.Error($"拉起应用失败：{ex.Message}");
        }
    }

    private static void TryDeleteDir(string dir, UpdateLogger log)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            log.Warn($"清理暂存失败：{dir}（{ex.Message}）");
        }
    }
}
