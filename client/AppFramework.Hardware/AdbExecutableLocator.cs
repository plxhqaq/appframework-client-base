using System.ComponentModel;
using System.Diagnostics;

namespace AppFramework.Hardware;

/// <summary>在固定候选范围内查找并验证 ADB，可执行文件探测不会无限等待。</summary>
public static class AdbExecutableLocator
{
    private const int MaximumCandidates = 24;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(12);

    public static async Task<string?> DetectAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TotalTimeout);
        foreach (string candidate in GetCandidates())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? executable = candidate == "adb" ? candidate : Path.GetFullPath(candidate);
            if (executable != "adb" && !File.Exists(executable))
            {
                continue;
            }

            if (await ProbeAsync(executable, timeout.Token).ConfigureAwait(false))
            {
                return executable;
            }
        }

        return null;
    }

    public static IReadOnlyList<string> GetCandidates()
    {
        List<string> candidates = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                string fullPath = Path.GetFullPath(path);
                if (seen.Add(fullPath))
                {
                    candidates.Add(fullPath);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        // 先看应用根目录：内置 adb 子目录、以及直接放在根目录的 adb.exe。
        string baseDirectory = AppContext.BaseDirectory;
        Add(Path.Combine(baseDirectory, "adb", "adb.exe"));
        Add(Path.Combine(baseDirectory, "adb.exe"));

        // 再向上找一层：便携部署常把 adb 放在安装根目录的上一层（adb.exe 或 adb\adb.exe）。
        DirectoryInfo? parentDirectory = Directory.GetParent(
            baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parentDirectory is not null)
        {
            Add(Path.Combine(parentDirectory.FullName, "adb.exe"));
            Add(Path.Combine(parentDirectory.FullName, "adb", "adb.exe"));
        }

        foreach (string variable in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
        {
            string? root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(root))
            {
                Add(Path.Combine(root, "platform-tools", "adb.exe"));
            }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe"));
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Add(Path.Combine(programFiles, "Android", "platform-tools", "adb.exe"));
        Add(Path.Combine(programFiles, "Android", "android-sdk", "platform-tools", "adb.exe"));

        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        foreach (string directory in (pathVariable ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            Add(Path.Combine(directory.Trim('"'), "adb.exe"));
            if (candidates.Count >= MaximumCandidates - 1)
            {
                break;
            }
        }

        if (candidates.Count < MaximumCandidates)
        {
            candidates.Add("adb");
        }

        return candidates;
    }

    private static async Task<bool> ProbeAsync(string executable, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = executable,
            Arguments = "version",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        try
        {
            using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("ADB 进程启动失败。");
            Task waitTask = process.WaitForExitAsync(cancellationToken);
            Task completed = await Task.WhenAny(waitTask, Task.Delay(ProbeTimeout, cancellationToken)).ConfigureAwait(false);
            if (completed != waitTask)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                return false;
            }

            await waitTask.ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
