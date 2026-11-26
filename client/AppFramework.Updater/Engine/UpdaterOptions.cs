namespace AppFramework.Updater.Engine;

/// <summary>更新器运行参数（由本体拉起时经命令行传入，见 <see cref="UpdaterConstants"/> 契约）。</summary>
internal sealed record UpdaterOptions(
    string TargetDir,
    string StagedDir,
    string ManifestPath,
    int WaitPid,
    string ExePath,
    string? Branch,
    string? RollbackDir);

/// <summary>命令行解析（<c>--key value</c> 成对；值不含空格时由 OS 拆为独立 argv）。</summary>
internal static class UpdaterOptionsParser
{
    public static bool TryParse(string[] args, out UpdaterOptions? options, out string? error)
    {
        options = null;
        error = null;

        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }
            string value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[i + 1]
                : string.Empty;
            map[token] = value;
        }

        string target = map.GetValueOrDefault(UpdaterConstants.ArgTarget, string.Empty).Trim();
        string staged = map.GetValueOrDefault(UpdaterConstants.ArgStaged, string.Empty).Trim();
        string manifest = map.GetValueOrDefault(UpdaterConstants.ArgManifest, string.Empty).Trim();

        if (target.Length == 0 || staged.Length == 0 || manifest.Length == 0)
        {
            error = "缺少必需参数：--target / --staged / --manifest";
            return false;
        }

        int waitPid = int.TryParse(map.GetValueOrDefault(UpdaterConstants.ArgWaitPid, string.Empty), out int pid)
            ? pid
            : -1;

        string exe = map.GetValueOrDefault(UpdaterConstants.ArgExe, string.Empty).Trim();
        if (exe.Length == 0)
        {
            exe = Path.Combine(target, UpdaterConstants.MainExeName);
        }

        string? branch = NullIfEmpty(map.GetValueOrDefault(UpdaterConstants.ArgBranch));
        string? rollback = NullIfEmpty(map.GetValueOrDefault(UpdaterConstants.ArgRollback));

        options = new UpdaterOptions(
            Path.GetFullPath(target),
            Path.GetFullPath(staged),
            Path.GetFullPath(manifest),
            waitPid,
            Path.GetFullPath(exe),
            branch,
            rollback is null ? null : Path.GetFullPath(rollback));
        return true;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
