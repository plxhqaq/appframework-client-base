// ============================================================================
//  文件：PythonWorker.cs
//  说明：常驻 Python 工作进程（批量导出提速的最大项）。
//        现状问题：脚本每次调用都 Process.Start 起 python，导入 numpy/sklearn 单次 1~2 s；
//        一条明细里有几个拐点项就是几次冷启动（300 条 × 4 个拐点 ≈ 二十分钟）。
//        做法：按「解释器路径 + 脚本目录 + 脚本名」复用同一个进程，请求串行（lock 内写一行读一行）。
//        兜底：启动/交互失败由调用方回退一次性进程；30 分钟空闲自动关闭；应用退出统一关闭。
// ============================================================================

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Data.Processing.Tools.Python
{
    /// <summary>
    /// 常驻 Python 工作进程（内部类型，仅 <see cref="PythonOperatorRunner"/> 使用）。
    /// <para>
    /// 复用键 =（解释器路径，脚本目录，脚本名）：用户在设置里改 <c>PythonPath</c> 后键变化，
    /// 旧进程会被关闭并重建，不会用错解释器。
    /// </para>
    /// <para>
    /// 进程常驻期间，脚本（如 gmm_helper.py）已把 numpy/sklearn 导入完成、模型常驻内存，
    /// 后续请求只剩纯计算，这是老程序「秒级」出结果的原因。
    /// </para>
    /// </summary>
    internal sealed class PythonWorker : IDisposable
    {
        /// <summary>单次请求超时(ms)（与一次性进程实现同口径）</summary>
        private const int TimeoutMs = 30_000;

        /// <summary>空闲回收阈值：超过该时长未被使用则关闭进程（不长期占用内存）</summary>
        private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);

        /// <summary>工作进程表（键 → 进程）与其创建锁</summary>
        private static readonly ConcurrentDictionary<string, PythonWorker> Workers = new(StringComparer.OrdinalIgnoreCase);

        private static readonly object CreateGate = new();

        /// <summary>空闲检查定时器（1 分钟一次；静态构造，进程存活期间常驻）</summary>
        private static readonly Timer IdleTimer = new(ReapIdle, state: null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

        private static int _exitHookRegistered;

        private readonly object _ioGate = new();

        private readonly string _pythonPath;
        private readonly string _workingDirectory;
        private readonly string _scriptFileName;
        private readonly StringBuilder _stderr = new();

        private Process? _process;
        private DateTime _lastUsedUtc = DateTime.UtcNow;

        private PythonWorker(string pythonPath, string workingDirectory, string scriptFileName)
        {
            _pythonPath = pythonPath;
            _workingDirectory = workingDirectory;
            _scriptFileName = scriptFileName;
        }

        /// <summary>最近一次使用时间（空闲回收依据）</summary>
        private DateTime LastUsedUtc => _lastUsedUtc;

        /// <summary>
        /// 取（或创建）对应脚本的工作进程。惰性启动：只有真的发请求时才起进程。
        /// </summary>
        /// <param name="pythonPath">解释器路径</param>
        /// <param name="workingDirectory">脚本目录</param>
        /// <param name="scriptFileName">脚本名</param>
        public static PythonWorker GetOrCreate(string pythonPath, string workingDirectory, string scriptFileName)
        {
            string key = $"{pythonPath}|{workingDirectory}|{scriptFileName}";

            if (Workers.TryGetValue(key, out PythonWorker? existing))
            {
                return existing;
            }

            lock (CreateGate)
            {
                if (Workers.TryGetValue(key, out existing))
                {
                    return existing;
                }

                EnsureExitHook();
                PythonWorker created = new(pythonPath, workingDirectory, scriptFileName);
                Workers[key] = created;
                return created;
            }
        }

        /// <summary>
        /// 发一次请求（串行）：写一行 JSON、读一行 JSON。
        /// </summary>
        /// <param name="requestLine">请求 JSON（不含换行）</param>
        /// <param name="responseLine">成功时的响应行</param>
        /// <param name="error">失败原因（调用方据此回退一次性进程）</param>
        /// <returns>是否拿到了响应行</returns>
        public bool TryRequest(string requestLine, out string? responseLine, out string? error)
        {
            responseLine = null;
            error = null;

            lock (_ioGate)
            {
                _lastUsedUtc = DateTime.UtcNow;
                if (!EnsureStarted(out error))
                {
                    return false;
                }

                int stderrMark = _stderr.Length;

                try
                {
                    _process!.StandardInput.Write(requestLine);
                    _process.StandardInput.Write('\n');
                    _process.StandardInput.Flush();
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
                {
                    error = $"Python 工作进程写入失败：{ex.Message}";
                    KillProcess();
                    return false;
                }

                Task<string?> readLine = Task.Run(() => _process!.StandardOutput.ReadLine());
                if (!readLine.Wait(TimeoutMs))
                {
                    error = $"Python 调用超时（{TimeoutMs}ms）";
                    KillProcess();
                    return false;
                }

                responseLine = readLine.Result;
                if (string.IsNullOrEmpty(responseLine))
                {
                    // 进程被外部杀掉 / 脚本异常退出：标记为需重建，让下次调用重新拉起
                    error = $"Python 工作进程无输出（exit={SafeExitCode()}）{FormatStderr(stderrMark)}";
                    KillProcess();
                    return false;
                }

                // stderr 有新增内容：按既有口径记一条 Warn（不影响本次结果）
                string stderrText = CollectStderr(stderrMark);
                if (stderrText.Length > 0)
                {
                    AppLogger.Warn(
                        $"Python 脚本 stderr（{_scriptFileName}）：{stderrText}",
                        "PythonOperator", category: LogCategory.Data);
                }

                return true;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (_ioGate)
            {
                KillProcess();
            }
        }

        private bool EnsureStarted(out string? error)
        {
            error = null;
            if (_process is { HasExited: false })
            {
                return true;
            }

            KillProcess();
            _stderr.Clear();

            ProcessStartInfo startInfo = new()
            {
                FileName = _pythonPath,
                WorkingDirectory = _workingDirectory,
                // -E 忽略 PYTHONPATH/PYTHONHOME 等环境变量污染。不能用 -I：-I 等价于 -E -s，
                // 其中 -s 会屏蔽 user site-packages，而现场 numpy/sklearn 常由 pip --user 装在
                // %APPDATA%\Python\...\site-packages，用 -I 会让脚本 import 失败、GMM 静默回退 Otsu。
                Arguments = $"-E \"{_scriptFileName}\"",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            Process process = new() { StartInfo = startInfo };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    lock (_stderr)
                    {
                        _stderr.AppendLine(e.Data);
                    }
                }
            };

            try
            {
                if (!process.Start())
                {
                    process.Dispose();
                    error = "Python 进程启动失败";
                    return false;
                }
            }
            catch (Exception ex)
            {
                process.Dispose();
                error = $"Python 进程启动失败：{ex.Message}";
                return false;
            }

            process.BeginErrorReadLine();
            _process = process;
            return true;
        }

        /// <summary>关闭当前进程（关 stdin → 脚本读到 EOF 自行退出；不退就强杀，不留孤儿）</summary>
        private void KillProcess()
        {
            Process? process = _process;
            _process = null;
            if (process is null)
            {
                return;
            }

            try
            {
                if (!process.HasExited)
                {
                    try
                    {
                        process.StandardInput.Close();
                    }
                    catch
                    {
                        // stdin 可能已关闭/断开：忽略，交给下面的超时强杀
                    }

                    if (!process.WaitForExit(2000))
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
            }
            catch
            {
                // 进程可能已退出：忽略
            }
            finally
            {
                process.Dispose();
            }
        }

        private int SafeExitCode()
        {
            try
            {
                return _process is { HasExited: true } process ? process.ExitCode : -1;
            }
            catch
            {
                return -1;
            }
        }

        private string CollectStderr(int mark)
        {
            lock (_stderr)
            {
                return mark >= _stderr.Length ? string.Empty : _stderr.ToString(mark, _stderr.Length - mark).Trim();
            }
        }

        private string FormatStderr(int mark)
        {
            string text = CollectStderr(mark);
            return text.Length == 0 ? string.Empty : $"；stderr: {text}";
        }

        /// <summary>空闲回收：超过 <see cref="IdleTimeout"/> 未使用即关闭并移出表</summary>
        private static void ReapIdle(object? state)
        {
            List<PythonWorker> expired = [];
            DateTime now = DateTime.UtcNow;
            foreach (KeyValuePair<string, PythonWorker> pair in Workers)
            {
                if (now - pair.Value.LastUsedUtc > IdleTimeout && Workers.TryRemove(pair.Key, out PythonWorker? worker))
                {
                    expired.Add(worker);
                }
            }

            foreach (PythonWorker worker in expired)
            {
                worker.Dispose();
            }
        }

        /// <summary>
        /// 应用退出时关闭所有工作进程。父进程异常退出没来得及关时，
        /// 子进程会读到 stdin EOF 自行退出（脚本是 for line in sys.stdin 循环），不会留孤儿。
        /// </summary>
        private static void EnsureExitHook()
        {
            if (Interlocked.Exchange(ref _exitHookRegistered, 1) != 0)
            {
                return;
            }

            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                foreach (KeyValuePair<string, PythonWorker> pair in Workers)
                {
                    if (Workers.TryRemove(pair.Key, out PythonWorker? worker))
                    {
                        worker.Dispose();
                    }
                }
            };
        }
    }
}
