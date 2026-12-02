namespace AppFramework.Updater.Engine;

/// <summary>换文件事务结果。</summary>
internal sealed record SwapOutcome(bool Success, bool RolledBack, string Message);

/// <summary>
/// 换文件核心：预校验暂存 → 原子替换（可回滚）→ 落地校验 → 提交或还原。
/// 备份/还原全程用 <see cref="File.Move"/> 保证同卷原子；被占用做有限重试；
/// 任一步失败即从回滚目录还原原状，杜绝"半坏不可启动"（需求 5/8 的健壮性底线）。
/// </summary>
internal static class FileSwapper
{
    /// <summary>回滚动作：<paramref name="Backup"/> 为 null 表示目标原不存在（还原 = 删除新写入者）。</summary>
    internal sealed record RollbackAction(string Target, string? Backup);

    /// <summary>
    /// 预校验（不改动目标）：每条清单项要么在暂存里且哈希匹配，要么根本不需要换（装上的已是要望内容）。
    /// <para>
    /// 「暂存里没有」不等于「更新失败」：客户端只把差异文件下进暂存（本地未变的文件不下载），
    /// 而清单描述的是目标版本“应当存在的完整文件集”，所以本函数必须与 <see cref="Apply"/> 的
    /// 「未变跳过」用同一判据。早先这里一律按“暂存缺文件”判死，导致凡有未变文件的增量更新
    /// 都在预校验就整体失败（现场表现：更新器报“更新未完成”、版本号原样不动）。
    /// 真正该失败的是：暂存没有、目标也不是要望的内容。
    /// </para>
    /// </summary>
    public static SwapOutcome Preverify(UpdateManifestInfo manifest, string targetDir, string stagedDir)
    {
        foreach (UpdateFileEntry entry in manifest.Entries)
        {
            string staged;
            string target;
            try
            {
                staged = PathGuard.CombineSafe(stagedDir, entry.Path);
                target = PathGuard.CombineSafe(targetDir, entry.Path);
            }
            catch (InvalidOperationException ex)
            {
                return new SwapOutcome(false, false, $"清单路径非法：{entry.Path}（{ex.Message}）");
            }

            // 更新器自身正被运行中的进程占用：Preverify 与 Apply 要同一取舍，否则过了预校仍会死在换文件。
            if (IsUpdaterSelfPath(entry.Path))
            {
                continue;
            }

            if (!File.Exists(staged))
            {
                if (File.Exists(target) && HashUtil.MatchesFile(target, entry.Sha256))
                {
                    continue; // 已是目标内容，本次无需换
                }
                return new SwapOutcome(false, false, $"暂存缺文件且目标也不符：{entry.Path}");
            }
            if (!HashUtil.MatchesFile(staged, entry.Sha256))
            {
                return new SwapOutcome(false, false, $"暂存文件校验不符：{entry.Path}");
            }
        }
        return new SwapOutcome(true, false, "预校验通过");
    }

    /// <summary>
    /// 执行换文件事务。删除项的备份置于回滚目录的 <c>__deleted__</c> 命名空间下，避免与替换项路径冲突。
    /// 成功后删除回滚目录；失败则原地还原并保留日志。
    /// <paramref name="fileProgress"/> 为可选逐文件进度回调（已完成数, 总数），仅供 UI 提示，不影响事务语义；null 时不回调。
    /// </summary>
    public static SwapOutcome Apply(
        UpdateManifestInfo manifest,
        string[] deleteList,
        string stagedDir,
        string targetDir,
        string rollbackDir,
        UpdateLogger log,
        int retries = 5,
        int delayMs = 400,
        Action<int, int>? fileProgress = null)
    {
        var actions = new List<RollbackAction>();
        int total = manifest.Entries.Length + deleteList.Length;
        int done = 0;
        try
        {
            Directory.CreateDirectory(rollbackDir);

            foreach (UpdateFileEntry entry in manifest.Entries)
            {
                string target = PathGuard.CombineSafe(targetDir, entry.Path);
                string staged = PathGuard.CombineSafe(stagedDir, entry.Path);

                // 更新器自身目录：本进程正从那里运行，移动/覆盖它必失败（也不该失败才算对）。
                // 更新器 exe 由本体在更新器空闲时经“更新器分发通道”单独替换，不进增量换文件。
                if (IsUpdaterSelfPath(entry.Path))
                {
                    log.Info($"跳过更新器自身文件（不自替换）：{entry.Path}");
                    fileProgress?.Invoke(++done, total);
                    continue;
                }

                // 未变（已存在且哈希一致）跳过——只为真正差异落地。
                if (File.Exists(target) && HashUtil.MatchesFile(target, entry.Sha256))
                {
                    fileProgress?.Invoke(++done, total);
                    continue;
                }

                if (File.Exists(target))
                {
                    string backup = PathGuard.CombineSafe(rollbackDir, entry.Path);
                    EnsureParent(backup);
                    RetryIo(() =>
                    {
                        if (File.Exists(backup))
                        {
                            File.Delete(backup);
                        }
                        File.Move(target, backup);
                    }, retries, delayMs, log, $"备份 {entry.Path}");
                    actions.Add(new RollbackAction(target, backup));
                }
                else
                {
                    EnsureParent(target);
                    actions.Add(new RollbackAction(target, null));
                }

                RetryIo(() => File.Copy(staged, target, overwrite: true), retries, delayMs, log, $"写入 {entry.Path}");
                fileProgress?.Invoke(++done, total);
            }

            foreach (string rel in deleteList)
            {
                // 受保护的安装器侧载/维护目录（产品身份、数据目录、已装清单、adb/）：即使旧客户端误写进
                // 删除清单也不软删——删侧载会把授权版降级成非授权外观，删 adb 会让设备链路整体失联。
                if (IsProtectedDeletePath(rel))
                {
                    log.Info($"跳过受保护侧载/安装器目录（不随删除清单移除）：{rel}");
                    fileProgress?.Invoke(++done, total);
                    continue;
                }
                string target = PathGuard.CombineSafe(targetDir, rel);
                if (!File.Exists(target))
                {
                    fileProgress?.Invoke(++done, total);
                    continue;
                }
                string backup = PathGuard.CombineSafe(rollbackDir, "__deleted__/" + rel);
                EnsureParent(backup);
                RetryIo(() =>
                {
                    if (File.Exists(backup))
                    {
                        File.Delete(backup);
                    }
                    File.Move(target, backup);
                }, retries, delayMs, log, $"软删 {rel}");
                actions.Add(new RollbackAction(target, backup));
                fileProgress?.Invoke(++done, total);
            }
        }
        catch (Exception ex)
        {
            Restore(actions, log);
            return new SwapOutcome(false, true, $"换文件失败，已回滚：{ex.Message}");
        }

        // 落地校验：逐文件哈希；删除项确认已消失。
        foreach (UpdateFileEntry entry in manifest.Entries)
        {
            if (IsUpdaterSelfPath(entry.Path))
            {
                continue; // 上面有意跳过，就不能要求它等于包内哈希（否则必判“落地校验失败”）
            }
            string target = PathGuard.CombineSafe(targetDir, entry.Path);
            if (!HashUtil.MatchesFile(target, entry.Sha256))
            {
                Restore(actions, log);
                return new SwapOutcome(false, true, $"落地校验失败：{entry.Path}");
            }
        }
        foreach (string rel in deleteList)
        {
            if (IsProtectedDeletePath(rel))
            {
                continue; // 上面有意不删，就不能要求它“已消失”，否则必判“删除项仍存在”并回滚整次更新
            }
            if (File.Exists(PathGuard.CombineSafe(targetDir, rel)))
            {
                Restore(actions, log);
                return new SwapOutcome(false, true, $"删除项仍存在：{rel}");
            }
        }

        TryDeleteDir(rollbackDir, log);
        return new SwapOutcome(true, false, "换文件完成");
    }

    /// <summary>
    /// 是否为更新器自身目录（<c>{app}\Updater\</c>）内的条目：这些文件正被当前进程占用，
    /// 预校/换文件/落地校验三段都必须当成“不由本次增量维护”，否则更新永远自杀。
    /// </summary>
    private static bool IsUpdaterSelfPath(string relativePath)
    {
        string rel = relativePath.Replace('\\', '/').TrimStart('/');
        return rel.StartsWith(UpdaterConstants.UpdaterDirName + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 删除项是否为受保护路径：<c>{app}</c> 顶层安装器侧载文件（产品身份/数据目录/已装清单），
    /// 或安装器维护目录（<c>adb/</c>，解压自 platform-tools.zip）下的文件。二者都不是发布载荷，绝不软删。
    /// </summary>
    private static bool IsProtectedDeletePath(string relativePath)
    {
        string rel = relativePath.Replace('\\', '/').TrimStart('/');
        int slash = rel.IndexOf('/');
        if (slash < 0)
        {
            foreach (string name in UpdaterConstants.ProtectedSidecarFileNames)
            {
                if (string.Equals(rel, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false; // 仅顶层文件参与侧载白名单
        }

        string root = rel[..slash];
        foreach (string dir in UpdaterConstants.ProtectedSidecarDirNames)
        {
            if (string.Equals(root, dir, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static void Restore(List<RollbackAction> actions, UpdateLogger log)
    {
        for (int i = actions.Count - 1; i >= 0; i--)
        {
            RollbackAction a = actions[i];
            try
            {
                if (a.Backup is null)
                {
                    if (File.Exists(a.Target))
                    {
                        File.Delete(a.Target);
                    }
                }
                else
                {
                    EnsureParent(a.Target);
                    if (File.Exists(a.Target))
                    {
                        File.Delete(a.Target);
                    }
                    File.Move(a.Backup, a.Target);
                }
            }
            catch (Exception ex)
            {
                log.Error($"回滚单项失败：{a.Target}（{ex.Message}）");
            }
        }
    }

    private static void RetryIo(Action action, int retries, int delayMs, UpdateLogger log, string what)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException ex) when (attempt < retries)
            {
                log.Warn($"{what} 第 {attempt} 次失败（占用/IO），{delayMs}ms 后重试：{ex.Message}");
                Thread.Sleep(delayMs);
            }
        }
    }

    private static void EnsureParent(string path) =>
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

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
            log.Warn($"清理目录失败：{dir}（{ex.Message}）");
        }
    }
}
