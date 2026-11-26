// ============================================================================
//  文件：PythonOperatorRunner.cs
//  说明：通用 Python 算子执行器（DI 单例）。
//        主路径 = 常驻 Python 工作进程（PythonWorker，按「解释器+目录+脚本」复用，请求串行）；
//        工作进程不可用时回退一次性子进程（起进程 → 写一行 → 关 stdin → 读一行）。
//        WorkingDirectory 指向 Data\PythonScripts（安装载荷落位；旧根目录仅作缺脚本兜底）；
//        stderr 全量捕获写日志；默认 30s 超时 kill。
//        PythonPath 每次调用动态从 SoftwareSettings 读取（配置即时生效，键变化则重建工作进程）。
//        所有失败均以 PythonOperationResult.Fail 返回，不向调用方抛异常。
// ============================================================================

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;

namespace AppFramework.Data.Processing.Tools.Python
{
    /// <summary><see cref="IPythonOperatorRunner"/> 的子进程实现。</summary>
    public sealed class PythonOperatorRunner : IPythonOperatorRunner
    {
        /// <summary>旧布局脚本目录名（相对程序根）：仅在 Data\PythonScripts 缺少目标脚本时兜底（开发机 bin / 旧安装残留根目录）。</summary>
        private const string ScriptDirectoryName = "PythonScripts";

        /// <summary>单次调用超时(ms)</summary>
        private const int TimeoutMs = 30_000;

        /// <summary>
        /// Python 响应 <c>result</c> 反序列化选项：读侧大小写不敏感、枚举按名与按整数皆可——对齐迁移前
        /// Newtonsoft <c>JToken.ToObject&lt;T&gt;()</c> 的宽松解码，避免将来算子结果 DTO 的属性大小写/枚举写法差异静默丢值。
        /// </summary>
        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() },
        };

        private readonly IConfigManager _configManager;

        /// <param name="configManager">配置管理器（动态读取 SoftwareSettings.PythonPath）</param>
        public PythonOperatorRunner(IConfigManager configManager)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        }

        /// <inheritdoc />
        public bool IsAvailable
        {
            get
            {
                string pythonPath = ResolvePythonPath();
                return !string.IsNullOrWhiteSpace(pythonPath) && File.Exists(pythonPath);
            }
        }

        /// <inheritdoc />
        public PythonOperationResult<T> Execute<T>(string scriptFileName, string functionName, object payload, CancellationToken cancellationToken = default)
        {
            string pythonPath = ResolvePythonPath();
            if (string.IsNullOrWhiteSpace(pythonPath) || !File.Exists(pythonPath))
            {
                return PythonOperationResult<T>.Fail("Python 路径未配置或解释器不存在");
            }

            string workingDirectory = ResolveScriptDirectory(scriptFileName);
            string scriptPath = Path.Combine(workingDirectory, scriptFileName);
            if (!File.Exists(scriptPath))
            {
                return PythonOperationResult<T>.Fail($"Python 脚本缺失：{scriptPath}");
            }

            string request = JsonSerializer.Serialize(new { function = functionName, args = payload });

            // 优先走常驻工作进程：省掉每次调用的 python 冷启动 + numpy/sklearn 导入（批量导出提速的主要来源）。
            // 请求串行（工作进程内部 lock），与「导出严格串行」的总口径一致。
            PythonWorker worker = PythonWorker.GetOrCreate(pythonPath, workingDirectory, scriptFileName);
            if (worker.TryRequest(request, out string? responseLine, out string? workerError))
            {
                return ParseResponse<T>(responseLine!);
            }

            // 工作进程不可用（启动失败/交互异常/超时）→ 回退一次性进程，保证功能不退化（只慢不坏）
            AppLogger.Warn(
                $"Python 常驻工作进程不可用，回退一次性进程（{scriptFileName}:{functionName}）：{workerError}",
                "PythonOperator", category: LogCategory.Data);
            return ExecuteOneShot<T>(pythonPath, workingDirectory, scriptFileName, request);
        }

        /// <summary>
        /// 一次性进程实现（回退路径）：起 python 进程 → 写一行请求 → 关 stdin → 读一行结果 → 等退出。
        /// </summary>
        private static PythonOperationResult<T> ExecuteOneShot<T>(
            string pythonPath, string workingDirectory, string scriptFileName, string request)
        {
            try
            {
                ProcessStartInfo startInfo = new()
                {
                    FileName = pythonPath,
                    WorkingDirectory = workingDirectory,
                    // -E 忽略 PYTHONPATH/PYTHONHOME 等环境变量污染。不能用 -I：-I 等价于 -E -s，
                    // 其中 -s 会屏蔽 user site-packages，而现场 numpy/sklearn 常由 pip --user 装在
                    // %APPDATA%\Python\...\site-packages，用 -I 会让脚本 import 失败、GMM 静默回退 Otsu。
                    Arguments = $"-E \"{scriptFileName}\"",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using Process process = new() { StartInfo = startInfo };
                StringBuilder stderr = new();
                process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is not null)
                    {
                        stderr.AppendLine(e.Data);
                    }
                };

                if (!process.Start())
                {
                    return PythonOperationResult<T>.Fail("Python 进程启动失败");
                }

                process.BeginErrorReadLine();

                string responseLine;
                try
                {
                    process.StandardInput.Write(request);
                    process.StandardInput.Write('\n');
                    process.StandardInput.Flush();
                    process.StandardInput.Close();

                    responseLine = process.StandardOutput.ReadLine() ?? string.Empty;

                    if (!process.WaitForExit(TimeoutMs))
                    {
                        TryKill(process);
                        return PythonOperationResult<T>.Fail($"Python 调用超时（{TimeoutMs}ms）");
                    }
                }
                catch (Exception ex)
                {
                    TryKill(process);
                    return PythonOperationResult<T>.Fail($"Python 调用交互异常：{ex.Message}");
                }

                string errorText = stderr.ToString().Trim();
                if (!string.IsNullOrEmpty(errorText))
                {
                    AppLogger.Warn($"Python 脚本 stderr（{scriptFileName}）：{errorText}", "PythonOperator", category: LogCategory.Data);
                }

                if (string.IsNullOrWhiteSpace(responseLine))
                {
                    return PythonOperationResult<T>.Fail($"Python 无结果输出（exit={process.ExitCode}）；stderr: {errorText}");
                }

                return ParseResponse<T>(responseLine);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Python 算子调用异常（{scriptFileName}）：{ex.Message}", ex, "PythonOperator", category: LogCategory.Data);
                return PythonOperationResult<T>.Fail(ex.Message);
            }
        }

        /// <summary>解析 stdout 单行协议 JSON（{"ok":bool,"result":...,"error":"..."}）。internal 仅为本工程测试工程开放跨解码护栏。</summary>
        internal static PythonOperationResult<T> ParseResponse<T>(string responseLine)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(responseLine);
                JsonElement root = doc.RootElement;

                bool ok = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("ok", out JsonElement okEl)
                    && okEl.ValueKind == JsonValueKind.True;
                if (!ok)
                {
                    string error = root.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.String
                        ? errEl.GetString() ?? "Python 返回失败"
                        : "Python 返回失败";
                    return PythonOperationResult<T>.Fail(error);
                }

                if (!root.TryGetProperty("result", out JsonElement resultEl) || resultEl.ValueKind == JsonValueKind.Null)
                {
                    return PythonOperationResult<T>.Fail("Python 结果缺少 result 字段");
                }

                T? result = resultEl.Deserialize<T>(ReadOptions);
                if (result is null)
                {
                    return PythonOperationResult<T>.Fail("Python 结果为空");
                }

                return PythonOperationResult<T>.Ok(result);
            }
            catch (Exception ex)
            {
                return PythonOperationResult<T>.Fail($"Python 结果解析失败：{ex.Message}；原始行：{responseLine}");
            }
        }

        /// <summary>
        /// 解析脚本目录：优先 <c>{app}\Data\PythonScripts</c>（安装载荷落位），
        /// 该目录缺目标脚本时回退旧布局 <c>{app}\PythonScripts</c>（开发机 bin 与旧安装残留根目录）。
        /// 回调粒度按脚本判断而非目录存在：空目录不能抢走旧目录里仍可用的脚本。
        /// </summary>
        private static string ResolveScriptDirectory(string scriptFileName)
        {
            string dataDirectory = AppPathPlaceholder.DefaultPythonScriptsDirectory;
            if (File.Exists(Path.Combine(dataDirectory, scriptFileName)))
            {
                return dataDirectory;
            }

            return Path.Combine(AppContext.BaseDirectory, ScriptDirectoryName);
        }

        /// <summary>动态读取配置的 Python 解释器路径。</summary>
        private string ResolvePythonPath()
        {
            try
            {
                return _configManager.Peek<SoftwareSettings, string>(s => s.PythonPath) ?? string.Empty;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"读取 PythonPath 配置失败：{ex.Message}", ex, "PythonOperator", category: LogCategory.Config);
                return string.Empty;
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
                // 进程可能已退出：忽略
            }
        }
    }
}
