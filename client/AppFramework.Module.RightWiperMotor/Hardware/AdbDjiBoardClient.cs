using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Android;

namespace AppFramework.Module.RightWiperMotor.Hardware;

public sealed class AdbDjiBoardClient : IBoardCommunicationClient
{
    private static readonly IReadOnlyDictionary<AdbDjiRegister, string> Hashes =
        new Dictionary<AdbDjiRegister, string>
        {
            [AdbDjiRegister.RotatingMotorCurrent] = "af55f49b",
            [AdbDjiRegister.OutputTerminalRotationalSpeed] = "2be5afbc",
            [AdbDjiRegister.PotentiometerVoltage] = "5d51cd86",
            [AdbDjiRegister.SteppingMotorSwingsOutCurrent] = "1810ba4a",
            [AdbDjiRegister.ProductLayoutControl] = "82fe565b",
            [AdbDjiRegister.RotationalVoltageControl] = "8dc4c8a0",
            [AdbDjiRegister.OutputTerminalRotationalSpeedControl] = "a65ab9b0",
            [AdbDjiRegister.ZeroHallState] = "33cdc849",
        };

    // 连接成功后连续复核次数与间隔：ADB 列表里出现设备只说明这一刻可见，
    // 开机瞬间可能刚连上又掉，必须确认连接稳定后才算真正连接成功。
    private const int ConnectStabilityChecks = 3;
    private static readonly TimeSpan ConnectStabilityInterval = TimeSpan.FromMilliseconds(300);
    private const int MaxTransientAttempts = 3;
    private static readonly TimeSpan TransientRecoveryDelay = TimeSpan.FromMilliseconds(500);

    // 板卡命令必须严格串行：上一条 dji_mb_ctrl 返回结果后才能发下一条，否则指令会被吞。
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly TimeSpan _commandGateTimeout;
    private IAndroidDevice? _androidDevice;

    public AdbDjiBoardClient(IAndroidDevice androidDevice)
        : this(androidDevice, commandGateTimeout: null)
    {
    }

    /// <param name="commandGateTimeout">等待上一条板卡命令结束的上限；null 取默认 30 秒。</param>
    public AdbDjiBoardClient(IAndroidDevice androidDevice, TimeSpan? commandGateTimeout)
    {
        _androidDevice = androidDevice ?? throw new ArgumentNullException(nameof(androidDevice));
        _commandGateTimeout = commandGateTimeout ?? TimeSpan.FromSeconds(30);
        if (_commandGateTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(commandGateTimeout), _commandGateTimeout, "命令闸等待超时必须大于 0。");
        }
    }

    /// <summary>硬件热重载后切换到注册表中的新设备实例（null = 当前无绑定设备）。</summary>
    public void Rebind(IAndroidDevice? androidDevice)
        => Volatile.Write(ref _androidDevice, androidDevice);

    public async Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
    {
        IAndroidDevice? device = Volatile.Read(ref _androidDevice);
        if (device is null)
        {
            return false;
        }

        try
        {
            if (!await device.ConnectAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            if (device is not IAndroidBoardDevice boardDevice)
            {
                return true;
            }

            // 逐次复核：任一时刻不可用即视为连接抖动，交由上层重新连接，
            // 避免“读到连接成功、下一条指令却报设备不存在”。
            for (int check = 1; check <= ConnectStabilityChecks; check++)
            {
                if (check > 1)
                {
                    await Task.Delay(ConnectStabilityInterval, cancellationToken).ConfigureAwait(false);
                }

                if (!await boardDevice.IsAvailableAsync(cancellationToken).ConfigureAwait(false))
                {
                    AppLogger.Warn(
                        string.Format(
                            LanguageManager.Instance["ADB_ConnectUnstable"],
                            boardDevice.SerialNumber,
                            check),
                        "RightWiperMotor",
                        LogCategory.Device);
                    return false;
                }
            }

            return true;
        }
        catch (ObjectDisposedException)
        {
            // 热重载替换实例的瞬间可能拿到刚被释放的旧设备：由测试启动循环下一轮重试新实例。
            return false;
        }
    }

    public Task<int> ReadInt32Async(AdbDjiRegister register, CancellationToken cancellationToken = default)
        => ReadInt32Async(register, AndroidCommandKind.Read, cancellationToken);

    public Task<int> ReadInt32Async(
        AdbDjiRegister register,
        AndroidCommandKind kind,
        CancellationToken cancellationToken = default)
        => ReadWriteAsync(register, null, kind, cancellationToken);

    public Task WriteInt32Async(AdbDjiRegister register, int value, CancellationToken cancellationToken = default)
        => WriteInt32Async(register, value, AndroidCommandKind.Write, cancellationToken);

    public Task WriteInt32Async(
        AdbDjiRegister register,
        int value,
        AndroidCommandKind kind,
        CancellationToken cancellationToken = default)
        => ReadWriteAsync(register, value, kind, cancellationToken);

    private async Task<int> ReadWriteAsync(
        AdbDjiRegister register,
        int? value,
        AndroidCommandKind kind,
        CancellationToken cancellationToken)
    {
        if (!await WaitCommandGateAsync(cancellationToken).ConfigureAwait(false))
        {
            // 排队超时：上一条板卡指令异常滞留未释放闸。放弃本条按“已收到反馈”继续，
            // 避免整轮测试卡死在这条指令上（现场表现为停在某条日志、急停也无法复位）。
            AppLogger.Warn(
                string.Format(LanguageManager.Instance["ADB_GateWaitTimeoutContinue"], register),
                "RightWiperMotor",
                LogCategory.Device);
            return 0;
        }

        try
        {
            string hash = Hashes[register];
            string payload = value is null
                ? $"dji_mb_ctrl -S test -R diag -q 1 -g 3 -t 6 -s 3 -c 0xf8 -4 {hash}"
                : $"dji_mb_ctrl -S test -R diag -q 1 -g 3 -t 6 -s 3 -c 0xf9 -8 {ToBigEndianHex(value.Value)}{hash}";

            for (int attempt = 1; ; attempt++)
            {
                IAndroidDevice? device = Volatile.Read(ref _androidDevice)
                    ?? throw new InvalidOperationException(LanguageManager.Instance["ADB_NoAndroidDevice"]);

                string output;
                try
                {
                    output = await device.ExecuteAdbAsync(["shell", payload], kind, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException ex)
                {
                    // 板卡反馈超时按“已收到反馈”继续：命令通道严格串行，卡住整轮测试比丢一次读数更糟。
                    AppLogger.Warn(
                        string.Format(LanguageManager.Instance["ADB_FeedbackTimeoutContinue"], ex.Message),
                        "RightWiperMotor",
                        LogCategory.Device);
                    return 0;
                }
                catch (Exception ex) when (attempt < MaxTransientAttempts && IsTransientTransportFailure(ex))
                {
                    // 连接抖动（如开机瞬间 USB 重枚举）：重连后重发，不把一次抖动抛给上层中止测试。
                    AppLogger.Warn(
                        string.Format(LanguageManager.Instance["ADB_TransientRetry"], attempt, ex.Message),
                        "RightWiperMotor",
                        LogCategory.Device);
                    await Task.Delay(TransientRecoveryDelay, cancellationToken).ConfigureAwait(false);
                    await TryRecoverConnectionAsync(device, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    return ParseResponse(output);
                }
                catch (InvalidDataException ex)
                {
                    // 有反馈但无法解析时同样按收到反馈处理，避免一条异常报文把整轮测试拖死。
                    AppLogger.Warn(
                        string.Format(LanguageManager.Instance["ADB_ResponseUnparsedContinue"], ex.Message),
                        "RightWiperMotor",
                        LogCategory.Device);
                    return 0;
                }
            }
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private static bool IsTransientTransportFailure(Exception exception)
        => exception switch
        {
            AdbCommandException adb => adb.IsTransientConnectionFailure,
            // “设备尚未连接”与热重载换实例的已释放对象（派生自 InvalidOperationException）都可直接重连重发。
            InvalidOperationException => true,
            _ => false,
        };

    private static async Task TryRecoverConnectionAsync(IAndroidDevice device, CancellationToken cancellationToken)
    {
        try
        {
            await device.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            await device.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.Warn(
                string.Format(LanguageManager.Instance["ADB_ReconnectFailed"], ex.Message),
                "RightWiperMotor",
                LogCategory.Device);
        }
    }

    /// <summary>
    /// 有界等待板卡命令闸。返回 false 表示等待超时；超时后若闸稍后释放，会立即归还，避免永久占用。
    /// </summary>
    private async Task<bool> WaitCommandGateAsync(CancellationToken cancellationToken)
    {
        Task waitTask = _commandGate.WaitAsync(cancellationToken);
        if (waitTask.IsCompletedSuccessfully)
        {
            return true;
        }

        Task timeoutTask = Task.Delay(_commandGateTimeout, cancellationToken);
        Task first = await Task.WhenAny(waitTask, timeoutTask).ConfigureAwait(false);
        if (first == waitTask)
        {
            // 传播等待期间的取消异常。
            await waitTask.ConfigureAwait(false);
            return true;
        }

        _ = waitTask.ContinueWith(
            static (task, state) =>
            {
                if (task.Status == TaskStatus.RanToCompletion)
                {
                    ((SemaphoreSlim)state!).Release();
                }
            },
            _commandGate,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        cancellationToken.ThrowIfCancellationRequested();
        return false;
    }

    internal static int ParseResponse(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_ResponseEmpty"], "<empty>");
        }

        // dji_mb_ctrl 每次进程启动都会先打印 DUSS/HAL 初始化日志（含
        // "dlsym ... error: undefined symbol"），它们与本条指令成败无关，
        // 因此只在 Send/Resp 收发报文段内判定失败标记。
        int sendIndex = response.IndexOf("Send message", StringComparison.Ordinal);
        int respIndex = response.IndexOf("Resp message", StringComparison.Ordinal);
        int interactionIndex = sendIndex >= 0 ? sendIndex : respIndex;
        if (interactionIndex >= 0 && ContainsFailureMarker(response[interactionIndex..]))
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_CommandFailed"], response);
        }

        if (respIndex < 0)
        {
            if (ContainsFailureMarker(response))
            {
                throw InvalidResponse(LanguageManager.Instance["ADB_CommandFailed"], response);
            }

            throw InvalidResponse(LanguageManager.Instance["ADB_MissingResp"], response);
        }
        int dataIndex = response.IndexOf("data:", respIndex, StringComparison.Ordinal);
        if (dataIndex < 0)
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_MissingData"], response);
        }

        string[] tokens = response[(dataIndex + 5)..]
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 4)
        {
            throw InvalidResponse(LanguageManager.Instance["ADB_DataTooShort"], response);
        }

        byte[] bytes = new byte[4];
        for (int i = 0; i < bytes.Length; i++)
        {
            string token = tokens[tokens.Length - 4 + i];
            if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
            {
                throw InvalidResponse(
                    string.Format(LanguageManager.Instance["ADB_InvalidHex"], token),
                    response);
            }
        }
        if (!BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }
        return BitConverter.ToInt32(bytes, 0);
    }

    private static bool ContainsFailureMarker(string text)
        => text.Contains("operation fail", StringComparison.OrdinalIgnoreCase)
           || text.Contains("error:", StringComparison.OrdinalIgnoreCase);

    private static InvalidDataException InvalidResponse(string reason, string response)
        => new($"{reason}{Environment.NewLine}{string.Format(LanguageManager.Instance["ADB_RawResponse"], response)}");

    private static string ToBigEndianHex(int value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(bytes);
        }
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
