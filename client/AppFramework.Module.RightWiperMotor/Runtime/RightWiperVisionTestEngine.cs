using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

/// <summary>右边刷视觉检测测试引擎，承载 TR155 原测试流程。</summary>
public sealed class RightWiperVisionTestEngine : IRightWiperTestEngine
{
    private const int ReadSettleMs = 500;
    private const int SpecialSettleMs = 1000;
    private const int PollIntervalMs = 100;
    // 触发前把触发位拉回 0 的最大尝试次数：触发边沿由软件保证，不依赖 PLC 自复位。
    private const int TriggerResetAttempts = 10;
    // 主板命令期间观察 PLC 报警（急停）的轮询间隔。
    private const int BoardAlarmWatchIntervalMs = 300;

    private readonly IServoPressTransport _plc;
    private readonly IBoardCommunicationClient _board;
    private readonly RightWiperVisionProfileSection _profile;
    private readonly RightWiperStationSection _station;
    private readonly RightWiperPlcAddresses _addresses;
    private readonly int _stationNumber;
    private readonly string _stationName;
    private readonly string _profileName;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTime> _clock;
    private readonly Action<string> _progress;
    private readonly Action<RightWiperNumericTestResult> _resultReported;
    private readonly TimeSpan _boardCommandWatchdog;

    public RightWiperVisionTestEngine(
        IServoPressTransport plc,
        IBoardCommunicationClient board,
        RightWiperVisionProfileSection profile,
        RightWiperStationSection station,
        RightWiperPlcAddresses addresses,
        int stationNumber,
        string stationName,
        string profileName,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTime>? clock = null,
        Action<string>? progress = null,
        Action<RightWiperNumericTestResult>? resultReported = null,
        TimeSpan? boardCommandWatchdog = null)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _station = station ?? throw new ArgumentNullException(nameof(station));
        _addresses = addresses ?? throw new ArgumentNullException(nameof(addresses));
        _stationNumber = stationNumber;
        _stationName = stationName;
        _profileName = profileName;
        _delay = delay ?? Task.Delay;
        _clock = clock ?? (() => DateTime.Now);
        _progress = progress ?? (_ => { });
        _resultReported = resultReported ?? (_ => { });
        _boardCommandWatchdog = boardCommandWatchdog ?? board.CommandWatchdog;
    }

    public async Task<RightWiperTestSnapshot> RunAsync(
        string serialNumber,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serialNumber);
        IReadOnlyList<string> validationErrors = _profile.Validate();
        if (validationErrors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, validationErrors));
        }

        DateTime startedAt = _clock();
        List<string> messages = [];
        List<int> hallSequence = [];
        var numeric = _profile.GetNumericItems()
            .ToDictionary(item => item.TestName, item => RightWiperNumericTestResult.Unfinished(item.TestName, item.Unit, item.RangeText));
        bool? rotationDirectionPassed = null;
        int? rotationDirectionRaw = null;
        bool? takebackHallPassed = null;
        bool started = false;
        bool completed = false;
        bool alarmAborted = false;
        string? error = null;

        void Report(string message)
        {
            messages.Add(message);
            _progress(message);
        }

        // 判定单项后立即入库并回报主页，实现表格实时显示（最终快照仍取同一份结果）。
        void Record(RightWiperNumericItemSetting item, double? rawValue)
        {
            RightWiperNumericTestResult result = item.Judge(rawValue);
            numeric[item.TestName] = result;
            _resultReported(result);
        }

        string T(string key) => LanguageManager.Instance[key];

        try
        {
            Report(T("RW_Log_WriteStart"));
            started = true;
            await WritePlcAsync(_addresses.Start, 2, cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_WaitBoard"));
            if (!await RunBoardCommandAsync(token => _board.ConnectAsync(token), cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(T("RW_Error_BoardNotFound"));
            }
            Report(T("RW_Log_BoardReady"));

            Report(string.Format(T("RW_Log_VisionFirstSpeed"), _profile.FirstSpeed));
            await WriteBoardAsync(AdbDjiRegister.OutputTerminalRotationalSpeedControl, _profile.FirstSpeed, cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(ReadSettleMs), cancellationToken).ConfigureAwait(false);
            List<int> currents = [];
            for (int i = 0; i < _profile.ClosedLoopReadTimes; i++)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                currents.Add(await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false));
                if (i < _profile.ClosedLoopReadTimes - 1)
                {
                    await _delay(TimeSpan.FromMilliseconds(_profile.ClosedLoopReadIntervalMs), cancellationToken).ConfigureAwait(false);
                }
            }

            TrimExtremes(currents);
            double closedLoopCurrent = currents.Count > 0 ? currents.Average() : double.NaN;
            await _delay(TimeSpan.FromMilliseconds(SpecialSettleMs), cancellationToken).ConfigureAwait(false);
            int closedLoopSpeed = await ReadBoardAsync(AdbDjiRegister.OutputTerminalRotationalSpeed, cancellationToken).ConfigureAwait(false);
            Record(_profile.ClosedLoopCurrent, closedLoopCurrent);
            Record(_profile.ClosedLoopSpeed, closedLoopSpeed);

            Report(string.Format(T("RW_Log_VisionSecondSpeed"), _profile.SecondSpeed));
            await WriteBoardAsync(AdbDjiRegister.OutputTerminalRotationalSpeedControl, _profile.SecondSpeed, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.PlcUnloadReadSeconds), cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_VisionLoad"));
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, true, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.LoadControl, _addresses.LoadReady, true, cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_VisionSampleLoad"));
            List<double> loadSpeeds = [];
            DateTime loadDeadline = DateTime.UtcNow.AddSeconds(_profile.PlcLoadReadSeconds);
            while (DateTime.UtcNow < loadDeadline)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                float speed = await ReadPlcAsync<float>(_addresses.RotationalSpeed, cancellationToken).ConfigureAwait(false);
                loadSpeeds.Add(Math.Abs(speed) * _profile.SpeedCoefficient);
                ushort direction = await ReadPlcAsync<ushort>(_addresses.RotationDirection, cancellationToken).ConfigureAwait(false);
                rotationDirectionRaw = direction;
                rotationDirectionPassed = direction == _profile.ExpectedRotationDirection;
                await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
            }

            TrimExtremes(loadSpeeds);
            double loadSpeed = Aggregate(loadSpeeds, _profile.LoadSpeedAggregation);
            int loadCurrent = await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false);
            Record(_profile.LoadCurrent, loadCurrent);
            Record(_profile.LoadSpeed, loadSpeed);
            await CollectHallSequenceAsync(hallSequence, stopWhenZero: true, cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_VisionStopUnload"));
            await WriteBoardAsync(AdbDjiRegister.OutputTerminalRotationalSpeedControl, 0, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.LoadControl, _addresses.LoadReady, false, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, false, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.PhotoControl, _addresses.PhotoReady, true, cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_SwingOut"));
            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 1, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.LayoutPauseSeconds), cancellationToken).ConfigureAwait(false);
            int layoutVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            Record(_profile.LayoutVoltage, layoutVoltage);

            Report(T("RW_Log_SwingIn"));
            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 0, cancellationToken).ConfigureAwait(false);
            // 收回过程电流只在步进电机运动期间有效：在收回到位等待窗口内尽早多次采样，取绝对值最大的一次。
            DateTime takebackStartedAt = _clock();
            int takebackCurrent = await SampleTakebackCurrentAsync(cancellationToken).ConfigureAwait(false);
            Record(_profile.TakebackCurrent, takebackCurrent);
            double remainingTakeback = Math.Max(0, _profile.TakebackPauseSeconds - (_clock() - takebackStartedAt).TotalSeconds);
            await WaitForDurationAsync(TimeSpan.FromSeconds(remainingTakeback), cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(ReadSettleMs), cancellationToken).ConfigureAwait(false);
            int takebackVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            Record(_profile.TakebackVoltage, takebackVoltage);

            Report(T("RW_Log_VisionHall"));
            await CollectHallSequenceAsync(hallSequence, stopWhenZero: false, cancellationToken).ConfigureAwait(false);
            takebackHallPassed = hallSequence.Count > 0
                                && hallSequence.Contains(0)
                                && hallSequence[^1] == 1;

            Report(T("RW_Log_VisionCamera"));
            await TriggerCameraAsync(cancellationToken).ConfigureAwait(false);
            await WaitCameraReadyAsync(cancellationToken).ConfigureAwait(false);
            double zeroAngle = await ReadPlcAsync<double>(_addresses.ZeroAngle, cancellationToken).ConfigureAwait(false);
            await ResetCameraTriggerAsync(cancellationToken).ConfigureAwait(false);
            Record(_profile.ZeroLocationAngle, zeroAngle);

            Report(T("RW_Log_StaticCurrent"));
            int staticCurrent = await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false);
            Record(_profile.StaticCurrent, staticCurrent);
            await SetOutputAsync(_addresses.PhotoControl, _addresses.PhotoReady, false, cancellationToken).ConfigureAwait(false);
            await WritePlcAsync(_addresses.Start, 0, cancellationToken).ConfigureAwait(false);
            completed = true;
        }
        catch (OperationCanceledException)
        {
            error = T("RW_Error_TestCancelled");
        }
        catch (RightWiperPlcAlarmException ex)
        {
            // PLC 报警：中止本轮测试并按老程序复位流程（不当作受控测试失败），由框架右下角报警卡片提示。
            error = ex.Message;
            alarmAborted = true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLogger.Error(
                string.Format(T("RW_Log_TestFailed"), _stationName, serialNumber, ex.Message),
                ex,
                "RightWiperMotor",
                category: LogCategory.Test);
        }
        finally
        {
            if (started && !completed)
            {
                await SafeCleanupAsync().ConfigureAwait(false);
            }
        }

        DateTime finishedAt = _clock();
        IReadOnlyList<RightWiperNumericTestResult> results = _profile.GetNumericItems()
            .Select(item => numeric[item.TestName])
            .ToArray();
        bool overallOk = completed
                         && results.All(item => item.IsOk == true)
                         && rotationDirectionPassed == true
                         && takebackHallPassed == true;
        if (completed)
        {
            Report(overallOk ? T("RW_Log_FinishedOk") : T("RW_Log_FinishedNg"));
        }
        else
        {
            Report(error ?? T("RW_Log_Incomplete"));
        }

        return new RightWiperTestSnapshot(
            _profile.ModuleId,
            _stationNumber,
            _stationName,
            serialNumber,
            _profileName,
            startedAt,
            finishedAt,
            completed,
            overallOk,
            error,
            results,
            messages.ToArray(),
            rotationDirectionPassed,
            rotationDirectionRaw,
            takebackHallPassed,
            hallSequence.ToArray(),
            AlarmAborted: alarmAborted);
    }

    private async Task CollectHallSequenceAsync(
        ICollection<int> sequence,
        bool stopWhenZero,
        CancellationToken cancellationToken)
    {
        await _delay(TimeSpan.FromMilliseconds(SpecialSettleMs), cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < 10; i++)
        {
            await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            int value = await ReadBoardAsync(AdbDjiRegister.ZeroHallState, cancellationToken).ConfigureAwait(false);
            sequence.Add(value);
            if ((stopWhenZero && value == 0) || (!stopWhenZero && value == 1))
            {
                return;
            }

            if (i < 9)
            {
                await _delay(TimeSpan.FromMilliseconds(SpecialSettleMs), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task SetOutputAsync(
        string control,
        string ready,
        bool active,
        CancellationToken cancellationToken)
    {
        // 每个输出指令（含复位为 0）都要等 PLC ready=1 确认操作完成，再同步清零 ready，才允许下一步。
        // 等待必须有界：单次超时与最大尝试次数来自档案（PLC 避让等待）：
        // 超时后重发控制值（电平指令可安全重发），达到最大尝试次数仍不就绪按受控失败收尾，
        // 避免 PLC 漏响应时工位永久卡在 Running。
        int maxAttempts = Math.Max(1, _profile.PlcReadyMaxAttempts);
        int readyTimeoutMs = Math.Max(1, (int)Math.Round(_profile.PlcReadyTimeoutSeconds * 1000));
        for (int attempt = 1; ; attempt++)
        {
            await WritePlcAsync(control, (ushort)(active ? 1 : 0), cancellationToken).ConfigureAwait(false);
            if (await TryWaitUntilReadyAsync(ready, readyTimeoutMs, cancellationToken).ConfigureAwait(false))
            {
                await WritePlcAsync(ready, 0, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (attempt >= maxAttempts)
            {
                throw new TimeoutException(string.Format(
                    LanguageManager.Instance["RW_Error_PlcReadyTimeout"],
                    readyTimeoutMs));
            }

            string retryMessage = string.Format(
                LanguageManager.Instance["RW_Log_PlcReadyRetry"],
                ready,
                readyTimeoutMs,
                attempt,
                maxAttempts);
            _progress(retryMessage);
            AppLogger.Warn($"[{_stationName}] {retryMessage}", "RightWiperMotor", category: LogCategory.Device);
        }
    }

    /// <summary>有界等待 ready=1：超过档案配置的 <see cref="RightWiperVisionProfileSection.PlcReadyTimeoutSeconds"/> 返回 false。</summary>
    private async Task<bool> TryWaitUntilReadyAsync(string readyAddress, int timeoutMs, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(timeoutMs);
        while (true)
        {
            await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            ushort ready = await ReadPlcAsync<ushort>(readyAddress, cancellationToken).ConfigureAwait(false);
            if (ready == 1)
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 触发视觉拍照：触发位靠上升沿生效，必须由软件保证每次触发都有 0→1 的边沿——
    /// 残留为 1 时先写 0 并回读确认，并清掉上一轮遗留的反馈位，避免把旧结果当成新反馈。
    /// </summary>
    private async Task TriggerCameraAsync(CancellationToken cancellationToken)
    {
        await EnsureCameraTriggerResetAsync(cancellationToken).ConfigureAwait(false);
        await ClearStaleReadyAsync(_addresses.CameraReady, cancellationToken).ConfigureAwait(false);
        await WritePlcAsync(_addresses.CameraTrigger, 1, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureCameraTriggerResetAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= TriggerResetAttempts; attempt++)
        {
            ushort trigger = await ReadPlcAsync<ushort>(_addresses.CameraTrigger, cancellationToken).ConfigureAwait(false);
            if (trigger == 0)
            {
                return;
            }

            if (attempt == 1)
            {
                string message = string.Format(
                    LanguageManager.Instance["RW_Log_CameraTriggerStuckReset"],
                    _addresses.CameraTrigger);
                _progress(message);
                AppLogger.Warn($"[{_stationName}] {message}", "RightWiperMotor", category: LogCategory.Device);
            }

            await WritePlcAsync(_addresses.CameraTrigger, 0, cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }

        ushort remaining = await ReadPlcAsync<ushort>(_addresses.CameraTrigger, cancellationToken).ConfigureAwait(false);
        if (remaining == 0)
        {
            return;
        }

        throw new TimeoutException(string.Format(
            LanguageManager.Instance["RW_Error_CameraTriggerStuck"],
            _addresses.CameraTrigger));
    }

    /// <summary>视觉检测完成后把触发位拉回 0：失败不影响本轮结果，下一轮触发前的复位会再次兜底。</summary>
    private async Task ResetCameraTriggerAsync(CancellationToken cancellationToken)
    {
        try
        {
            await WritePlcAsync(_addresses.CameraTrigger, 0, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.Warn(
                string.Format(LanguageManager.Instance["RW_Log_CameraTriggerResetFailed"], _stationName, ex.Message),
                "RightWiperMotor",
                category: LogCategory.Device);
        }
    }

    /// <summary>
    /// 等待视觉反馈：PLC 拍照/计算可能耗时较长，不设总超时；每 5 秒报一次等待进度，
    /// 真异常由 PLC 报警/急停中止（轮询中持续检查报警位）。
    /// </summary>
    private async Task WaitCameraReadyAsync(CancellationToken cancellationToken)
    {
        DateTime startedAt = DateTime.UtcNow;
        DateTime nextReportAt = startedAt.AddSeconds(5);
        while (true)
        {
            await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            ushort ready = await ReadPlcAsync<ushort>(_addresses.CameraReady, cancellationToken).ConfigureAwait(false);
            if (ready == 1)
            {
                await WritePlcAsync(_addresses.CameraReady, 0, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (DateTime.UtcNow >= nextReportAt)
            {
                nextReportAt = nextReportAt.AddSeconds(5);
                _progress(string.Format(
                    LanguageManager.Instance["RW_Log_CameraWaitFeedback"],
                    (int)(DateTime.UtcNow - startedAt).TotalSeconds));
            }

            await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>清掉上一轮/上一阶段残留的 ready=1，避免本次握手把旧确认当成新确认。</summary>
    private async Task ClearStaleReadyAsync(string readyAddress, CancellationToken cancellationToken)
    {
        ushort ready = await ReadPlcAsync<ushort>(readyAddress, cancellationToken).ConfigureAwait(false);
        if (ready == 1)
        {
            await WritePlcAsync(readyAddress, 0, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitForDurationAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            TimeSpan remaining = deadline - DateTime.UtcNow;
            await _delay(remaining < TimeSpan.FromMilliseconds(PollIntervalMs) ? remaining : TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ThrowIfAlarmAsync(CancellationToken cancellationToken)
    {
        ushort alarm = await ReadPlcAsync<ushort>(_addresses.Alarm, cancellationToken).ConfigureAwait(false);
        if (alarm == 1)
        {
            throw new RightWiperPlcAlarmException(LanguageManager.Instance["RW_Error_PlcAlarm"]);
        }
    }

    /// <summary>
    /// 主板写命令：命令在途期间持续观察 PLC 报警（急停可随时打断），并设远高于正常耗时的硬上限。
    /// 主板命令滞留时工位也能退出 Running，不再出现“永远测试中、急停无效”。
    /// </summary>
    private Task WriteBoardAsync(AdbDjiRegister register, int value, CancellationToken cancellationToken)
        => RunBoardCommandAsync(token => _board.WriteInt32Async(register, value, token), cancellationToken);

    private Task<int> ReadBoardAsync(AdbDjiRegister register, CancellationToken cancellationToken)
        => RunBoardCommandAsync(token => _board.ReadInt32Async(register, token), cancellationToken);

    private async Task RunBoardCommandAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
        => await RunBoardCommandAsync(
            async token =>
            {
                await operation(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 带看门狗的主板命令执行：每 <see cref="BoardAlarmWatchIntervalMs"/> 检查一次 PLC 报警；
    /// 报警立即中止（尽力取消底层命令以尽快释放命令闸），超过 <see cref="_boardCommandWatchdog"/>
    /// 按受控失败收尾。安全清理阶段不经过本方法——清理即使报警也要把停机指令发出去。
    /// 命令放到线程池启动：ADB 链路在首个 await 之前有同步段（adb 进程启动），
    /// 若同步段阻塞，调用线程不能被占用，否则看门狗和急停一起失效。
    /// </summary>
    private async Task<T> RunBoardCommandAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource commandCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<T> command = Task.Run(() => operation(commandCts.Token), CancellationToken.None);
        DateTime deadline = DateTime.UtcNow + _boardCommandWatchdog;
        while (true)
        {
            Task finished = await Task.WhenAny(
                command,
                Task.Delay(BoardAlarmWatchIntervalMs, cancellationToken)).ConfigureAwait(false);
            if (finished == command)
            {
                return await command.ConfigureAwait(false);
            }

            try
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                commandCts.Cancel();
                throw;
            }

            if (DateTime.UtcNow >= deadline)
            {
                commandCts.Cancel();
                throw new TimeoutException(string.Format(
                    LanguageManager.Instance["RW_Error_BoardCommandTimeout"],
                    (int)_boardCommandWatchdog.TotalMilliseconds));
            }
        }
    }

    /// <summary>
    /// 收回过程电流采样：在收回到位等待窗口内尽早并重复读取步进电机电流，取绝对值最大的一次，
    /// 避免单次读取落在运动结束后读到 0。
    /// </summary>
    private async Task<int> SampleTakebackCurrentAsync(CancellationToken cancellationToken)
    {
        int best = 0;
        DateTime deadline = _clock() + TimeSpan.FromSeconds(Math.Max(0, _profile.TakebackPauseSeconds));
        while (true)
        {
            int value = await ReadBoardAsync(AdbDjiRegister.SteppingMotorSwingsOutCurrent, cancellationToken).ConfigureAwait(false);
            if (Math.Abs(value) > Math.Abs(best))
            {
                best = value;
            }

            if (best != 0 || _clock() >= deadline)
            {
                return best;
            }

            await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WritePlcAsync(string address, ushort value, CancellationToken cancellationToken)
        => await WithTimeoutAsync(_plc.WriteAsync<ushort>(address, value, cancellationToken), _station.PlcCommandTimeoutMs, cancellationToken).ConfigureAwait(false);

    private async Task<T> ReadPlcAsync<T>(string address, CancellationToken cancellationToken)
        => await WithTimeoutAsync(_plc.ReadAsync<T>(address, cancellationToken), _station.PlcCommandTimeoutMs, cancellationToken).ConfigureAwait(false);

    private async Task SafeCleanupAsync()
    {
        using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task TryCleanupAsync(Func<CancellationToken, Task> action)
        {
            try
            {
                // 线程池启动 + 有界等待：ADB 链路若在同步段滞留，清理也不能被它拖住。
                await Task.Run(() => action(cleanupCts.Token), CancellationToken.None)
                    .WaitAsync(cleanupCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        // 清理直连板卡（不经报警看门狗）：报警/急停状态下也必须把停机与收回指令发出去。
        await TryCleanupAsync(token => _board.WriteInt32Async(AdbDjiRegister.OutputTerminalRotationalSpeedControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => _board.WriteInt32Async(AdbDjiRegister.ProductLayoutControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.LoadControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CylinderControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.PhotoControl, 0, token)).ConfigureAwait(false);
        // 触发位/反馈位必须复位：中止发生在触发与反馈之间时，残留的触发位会让下一轮没有上升沿。
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CameraTrigger, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CameraReady, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CylinderReady, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.LoadReady, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.PhotoReady, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.Start, 0, token)).ConfigureAwait(false);
    }

    private static async Task<T> WithTimeoutAsync<T>(Task<T> task, int timeoutMs, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            return await task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException(string.Format(
                LanguageManager.Instance["RW_Error_CommandTimeout"],
                timeoutMs));
        }
    }

    private static async Task WithTimeoutAsync(Task task, int timeoutMs, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            await task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException(string.Format(
                LanguageManager.Instance["RW_Error_CommandTimeout"],
                timeoutMs));
        }
    }

    private static void TrimExtremes<T>(IList<T> values) where T : IComparable<T>
    {
        if (values.Count > 2)
        {
            values.RemoveAt(IndexOfExtreme(values, max: true));
            values.RemoveAt(IndexOfExtreme(values, max: false));
        }
    }

    private static int IndexOfExtreme<T>(IList<T> values, bool max) where T : IComparable<T>
    {
        int index = 0;
        for (int i = 1; i < values.Count; i++)
        {
            int comparison = values[i].CompareTo(values[index]);
            if ((max && comparison > 0) || (!max && comparison < 0))
            {
                index = i;
            }
        }

        return index;
    }

    private static double Aggregate(IReadOnlyList<double> values, RightWiperLoadSpeedAggregation aggregation)
        => values.Count == 0
            ? double.NaN
            : aggregation switch
            {
                RightWiperLoadSpeedAggregation.Max => values.Max(),
                RightWiperLoadSpeedAggregation.Min => values.Min(),
                RightWiperLoadSpeedAggregation.Average => values.Average(),
                _ => double.NaN,
            };
}
