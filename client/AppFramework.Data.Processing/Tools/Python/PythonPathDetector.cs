// ============================================================================
//  文件：PythonPathDetector.cs
//  说明：Python 解释器自动探测（无状态静态工具）。候选按 py.exe 启动器 → PATH →
//        注册表 InstallPath → 常见安装目录顺序枚举，逐个起子进程 --version 探活，
//        首个成功者即命中。设置页「自动检测」按钮与启动自检共用本类，避免两处
//        探测口径漂移。全部失败只返回 null / false，不向调用方抛异常。
//        注意：探测要起子进程（每个候选秒级超时），调用方须放后台线程执行。
// ============================================================================

using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
// 本程序集内已有 AppFramework.Data.Processing.Registry 命名空间，会遮蔽同名类型 Registry，故用别名引用
using WinRegistry = Microsoft.Win32.Registry;

namespace AppFramework.Data.Processing.Tools.Python
{
    /// <summary>Python 解释器自动探测：枚举候选路径并逐个探活。</summary>
    public static class PythonPathDetector
    {
        /// <summary>探测首个可用的 python.exe；未找到返回 null。</summary>
        public static string? Detect()
        {
            return PickFirstValid(EnumerateCandidates(), IsValidExecutable);
        }

        /// <summary>从候选序列中取首个通过 <paramref name="validator"/> 的路径（空白跳过，校验异常视为不通过）。</summary>
        public static string? PickFirstValid(IEnumerable<string> candidates, Func<string, bool> validator)
        {
            ArgumentNullException.ThrowIfNull(candidates);
            ArgumentNullException.ThrowIfNull(validator);

            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                try
                {
                    if (validator(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // 单项探活失败（权限/路径非法）继续看下一项
                }
            }

            return null;
        }

        /// <summary>枚举候选解释器路径（按优先级：py.exe 解析 → PATH → 注册表 → 常见目录）。</summary>
        public static IEnumerable<string> EnumerateCandidates()
        {
            List<string> candidates = [];

            // 1) py.exe 启动器解析（C:\Windows\py.exe -3 -p）
            string pyLauncher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
            if (File.Exists(pyLauncher) && RunWithOutput(pyLauncher, "-3 -p", 3000, out string? resolved))
            {
                string? parsed = SplitFirstExistingPath(resolved);
                if (parsed is not null)
                {
                    candidates.Add(parsed);
                }
            }

            // 2) PATH 中的 python.exe
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }

                try
                {
                    string exe = Path.Combine(dir.Trim(), "python.exe");
                    if (File.Exists(exe))
                    {
                        candidates.Add(exe);
                    }
                }
                catch
                {
                    // PATH 条目可能非法，跳过
                }
            }

            // 3) 注册表 HKCU/HKLM\SOFTWARE\Python\PythonCore\*\InstallPath（含 Wow6432Node，取最高版本）
            candidates.AddRange(EnumerateRegistryPythons());

            // 4) 常见安装目录
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            AddGlobMatches(candidates, Path.Combine(localAppData, @"Programs\Python\Python3*", "python.exe"));
            AddGlobMatches(candidates, @"C:\Python3*\python.exe");

            return candidates.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>验证解释器可执行且 --version 在 3s 内成功。</summary>
        public static bool IsValidExecutable(string pythonExe)
        {
            if (!File.Exists(pythonExe))
            {
                return false;
            }

            return RunWithOutput(pythonExe, "--version", 3000, out _);
        }

        /// <summary>
        /// 检测 sklearn 是否可导入（失败仅表示需 pip 安装）。
        /// 口径必须与运行时一致：<see cref="PythonOperatorRunner"/> 用 <c>-E</c> 启动脚本，
        /// 这里同样带 <c>-E</c> 并要求退出码为 0——否则 stderr 有 Traceback 也会被判为“可用”，
        /// 造成设置页自检通过、实际运行时 import 失败、GMM 静默回退 Otsu。
        /// </summary>
        public static bool IsSklearnAvailable(string pythonExe)
        {
            return File.Exists(pythonExe) &&
                   RunWithOutput(pythonExe, "-E -c \"import sklearn\"", 8000, out _, requireZeroExit: true);
        }

        /// <summary>路径非空且解释器文件存在（不做探活，供启动检查快速判定）。</summary>
        public static bool IsUsable(string? pythonExe)
        {
            return !string.IsNullOrWhiteSpace(pythonExe) && File.Exists(pythonExe);
        }

        /// <summary>从多行输出中取首个存在的文件路径（兼容 py.exe -p 输出格式）。</summary>
        private static string? SplitFirstExistingPath(string? output)
        {
            if (string.IsNullOrWhiteSpace(output))
            {
                return null;
            }

            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();
                // py.exe -p 输出形如 " -3.13 -> C:\...\python.exe*"，取其中 .exe 路径子串
                int idx = line.IndexOf("python.exe", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string path = line.Substring(idx).TrimEnd('*', ' ');
                    if (File.Exists(path))
                    {
                        return path;
                    }
                }
            }

            return null;
        }

        /// <summary>枚举注册表登记的 Python 安装路径（按版本降序）。</summary>
        /// <remarks>注册表 API 仅 Windows 可用；本方法只在 Windows 客户端进程中调用。</remarks>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static IEnumerable<string> EnumerateRegistryPythons()
        {
            List<(Version? Ver, string Exe)> found = [];

            foreach (RegistryKey? root in new RegistryKey?[] { WinRegistry.CurrentUser, WinRegistry.LocalMachine })
            {
                if (root is null)
                {
                    continue;
                }

                foreach (string sub in new[] { @"SOFTWARE\Python\PythonCore", @"SOFTWARE\WOW6432Node\Python\PythonCore" })
                {
                    try
                    {
                        using RegistryKey? core = root.OpenSubKey(sub);
                        if (core is null)
                        {
                            continue;
                        }

                        foreach (string versionKey in core.GetSubKeyNames())
                        {
                            try
                            {
                                using RegistryKey? install = core.OpenSubKey($"{versionKey}\\InstallPath");
                                string? dir = install?.GetValue(null) as string;
                                if (string.IsNullOrWhiteSpace(dir))
                                {
                                    continue;
                                }

                                string exe = Path.Combine(dir.Trim('\\', '"'), "python.exe");
                                if (File.Exists(exe))
                                {
                                    Version.TryParse(versionKey.TrimStart('v', 'V'), out Version? ver);
                                    found.Add((ver, exe));
                                }
                            }
                            catch
                            {
                                // 单项读取失败忽略
                            }
                        }
                    }
                    catch
                    {
                        // 注册表项不存在忽略
                    }
                }
            }

            return found
                .OrderByDescending(f => f.Ver ?? new Version(0, 0))
                .Select(f => f.Exe)
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>将通配匹配到的文件加入候选列表。</summary>
        private static void AddGlobMatches(List<string> target, string pattern)
        {
            try
            {
                string? parent = Path.GetDirectoryName(pattern);
                string filePattern = Path.GetFileName(pattern);
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                {
                    // 常见目录含通配段（Python3*），逐级展开
                    AddWildcardMatches(target, pattern);
                    return;
                }

                target.AddRange(Directory.GetFiles(parent, filePattern));
            }
            catch
            {
                // 目录不存在/无权限忽略
            }
        }

        /// <summary>处理含通配中间目录段的路径（如 C:\Python3*\python.exe）。</summary>
        private static void AddWildcardMatches(List<string> target, string pattern)
        {
            try
            {
                string root = Path.GetPathRoot(pattern) ?? string.Empty;
                string[] segments = Path.GetDirectoryName(pattern)?.Split(Path.DirectorySeparatorChar) ?? [];
                string filePattern = Path.GetFileName(pattern);

                string current = root;
                foreach (string seg in segments)
                {
                    if (string.IsNullOrEmpty(seg))
                    {
                        continue;
                    }

                    if (seg.Contains('*') || seg.Contains('?'))
                    {
                        List<string> next = [];
                        foreach (string dir in Directory.GetDirectories(current, seg))
                        {
                            next.Add(dir);
                        }

                        if (next.Count == 0)
                        {
                            return;
                        }

                        // 多匹配时逐个展开（此处简化：仅保留全部匹配前缀合并处理）
                        foreach (string dir in next)
                        {
                            string remainder = Path.Combine(dir, string.Join(Path.DirectorySeparatorChar, segments.SkipWhile(s => s != seg).Skip(1)));
                            string full = Path.Combine(remainder, filePattern);
                            target.AddRange(SafeGlobFiles(full));
                        }

                        return;
                    }

                    current = Path.Combine(current, seg);
                }

                target.AddRange(SafeGlobFiles(Path.Combine(current, filePattern)));
            }
            catch
            {
                // 通配解析失败忽略
            }
        }

        private static IEnumerable<string> SafeGlobFiles(string pattern)
        {
            try
            {
                string? parent = Path.GetDirectoryName(pattern);
                string filePattern = Path.GetFileName(pattern);
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                {
                    return [];
                }

                return Directory.GetFiles(parent, filePattern);
            }
            catch
            {
                return [];
            }
        }

        /// <summary>以子进程运行命令并捕获 stdout（超时/异常返回 false）。</summary>
        /// <param name="requireZeroExit">为 true 时只以退出码判定成功，不把 stderr 内容当作成功信号。</param>
        private static bool RunWithOutput(string fileName, string arguments, int timeoutMs, out string? output, bool requireZeroExit = false)
        {
            output = null;
            try
            {
                ProcessStartInfo psi = new()
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using Process process = new() { StartInfo = psi };
                process.Start();
                string stdout = process.StandardOutput.ReadToEnd();
                // py.exe -p 输出可能在 stderr，合并读取
                string stderr = process.StandardError.ReadToEnd();

                if (!process.WaitForExit(timeoutMs))
                {
                    TryKill(process);
                    return false;
                }

                output = string.IsNullOrEmpty(stdout) ? stderr : stdout;
                return process.ExitCode == 0 || (!requireZeroExit && !string.IsNullOrWhiteSpace(output));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>尽力 kill 进程（忽略已退出/权限异常）。</summary>
        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // 已退出忽略
            }
        }
    }
}
