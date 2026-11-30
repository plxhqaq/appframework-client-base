using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace AppFramework.Module.RightWiperMotor.Hardware;

public sealed class AdbDjiBoardClient : IBoardCommunicationClient, IDisposable
{
    private static readonly IReadOnlyDictionary<AdbDjiRegister, string> Hashes =
        new Dictionary<AdbDjiRegister, string>
        {
            [AdbDjiRegister.RotatingMotorCurrent] = "af55f49b",
            [AdbDjiRegister.OutputTerminalRotationalSpeed] = "2be5afbc",
            [AdbDjiRegister.PotentiometerVoltage] = "5d51cd86",
            [AdbDjiRegister.SteppingMotorSwingsOutCurrent] = "1810ba4a",
            [AdbDjiRegister.ZeroHallState] = "33cdc849",
            [AdbDjiRegister.ProductLayoutControl] = "82fe565b",
            [AdbDjiRegister.OutputTerminalRotationalSpeedControl] = "a65ab9b0",
        };

    private readonly string _adbPath;
    private string _deviceId;
    private readonly int _commandTimeoutMs;
    private readonly int _rateLimitMs;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly object _rateSync = new();
    private DateTime _lastCommandUtc;
    private bool _disposed;

    public AdbDjiBoardClient(
        string? adbPath = null,
        string? deviceId = null,
        int commandTimeoutMs = 5000,
        int rateLimitMs = 800)
    {
        string bundledAdb = Path.Combine(AppContext.BaseDirectory, "adb", "adb.exe");
        _adbPath = string.IsNullOrWhiteSpace(adbPath)
            ? File.Exists(bundledAdb) ? bundledAdb : "adb"
            : adbPath;
        _deviceId = deviceId?.Trim() ?? string.Empty;
        _commandTimeoutMs = commandTimeoutMs > 0 ? commandTimeoutMs : 5000;
        _rateLimitMs = Math.Max(0, rateLimitMs);
    }

    public async Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
    {
        string output = await ExecuteAsync(["devices", "-l"], cancellationToken).ConfigureAwait(false);
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !parts[1].Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (_deviceId.Length == 0 || parts[0].Equals(_deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _deviceId = parts[0];
                return true;
            }
        }

        return false;
    }

    public Task<int> ReadInt32Async(AdbDjiRegister register, CancellationToken cancellationToken = default)
        => ReadWriteAsync(register, null, cancellationToken);

    public Task WriteInt32Async(AdbDjiRegister register, int value, CancellationToken cancellationToken = default)
        => ReadWriteAsync(register, value, cancellationToken);

    private async Task<int> ReadWriteAsync(
        AdbDjiRegister register,
        int? value,
        CancellationToken cancellationToken)
    {
        string hash = Hashes[register];
        string payload = value is null
            ? $"dji_mb_ctrl -S test -R diag -q 1 -g 3 -t 6 -s 3 -c 0xf8 -4 {hash}"
            : $"dji_mb_ctrl -S test -R diag -q 1 -g 3 -t 6 -s 3 -c 0xf9 -8 {ToBigEndianHex(value.Value)}{hash}";

        List<string> arguments = [];
        if (_deviceId.Length > 0)
        {
            arguments.Add("-s");
            arguments.Add(_deviceId);
        }

        arguments.Add("shell");
        arguments.Add(payload);
        string output = await ExecuteAsync(arguments, cancellationToken).ConfigureAwait(false);
        return ParseResponse(output);
    }

    private async Task<string> ExecuteAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!string.Equals(_adbPath, "adb", StringComparison.OrdinalIgnoreCase) && !File.Exists(_adbPath))
        {
            throw new FileNotFoundException("找不到 ADB 可执行文件", _adbPath);
        }

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            TimeSpan wait;
            lock (_rateSync)
            {
                DateTime now = DateTime.UtcNow;
                wait = _lastCommandUtc == default
                    ? TimeSpan.Zero
                    : TimeSpan.FromMilliseconds(_rateLimitMs) - (now - _lastCommandUtc);
                if (wait < TimeSpan.Zero)
                {
                    wait = TimeSpan.Zero;
                }

                _lastCommandUtc = now + wait;
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            ProcessStartInfo startInfo = new()
            {
                FileName = _adbPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("无法启动 ADB 进程");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_commandTimeoutMs);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                throw new TimeoutException($"ADB 命令超时（{_commandTimeoutMs}ms）");
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"ADB 命令失败（{process.ExitCode}）：{stderr.Trim()} {stdout.Trim()}");
            }

            return stdout;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private static int ParseResponse(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            throw new InvalidDataException("ADB 返回为空");
        }

        if (response.Contains("operation fail", StringComparison.OrdinalIgnoreCase)
            || response.Contains("error:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"ADB 命令执行失败：{response.Trim()}");
        }

        int respIndex = response.IndexOf("Resp message", StringComparison.Ordinal);
        if (respIndex < 0)
        {
            throw new InvalidDataException("ADB 返回缺少 Resp message");
        }

        int dataIndex = response.IndexOf("data:", respIndex, StringComparison.Ordinal);
        if (dataIndex < 0)
        {
            throw new InvalidDataException("ADB 返回缺少 data 段");
        }

        string[] tokens = response[(dataIndex + 5)..]
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 4)
        {
            throw new InvalidDataException("ADB 返回数据不足 4 字节");
        }

        byte[] bytes = new byte[4];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(tokens[tokens.Length - 4 + i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        if (!BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

        return BitConverter.ToInt32(bytes, 0);
    }

    private static string ToBigEndianHex(int value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }

        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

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
            // Best-effort cleanup; the original command error is more actionable.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _commandGate.Dispose();
    }
}
