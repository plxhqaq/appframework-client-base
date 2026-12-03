using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

public sealed class RightWiperTestEngine : IRightWiperTestEngine
{
    private const int PollIntervalMs = 100;
    // 启动电压/停止后留出整定时间，避免把启动冲击或尚未停稳的电流当作稳态读数。
    private const int CurrentSettleMs = 500;
    // PLC 输出/反馈握手的重发次数：超时后重发一次控制值（或复位触发位后重触发），仍不就绪按受控失败收尾。
    private const int PlcHandshakeAttempts = 2;
    // 触发前把触发位拉回 0 的最大尝试次数：触发边沿由软件保证，不依赖 PLC 自复位。
    private const int HeightTriggerResetAttempts = 10;
    // 主板命令期间观察 PLC 报警（急停）的轮询间隔：命令本身可能长时间不返回，必须由外层看门狗兜底。
    private const int BoardAlarmWatchIntervalMs = 300;

    private readonly IServoPressTransport _plc;
    private readonly IBoardCommunicationClient _board;
    private readonly RightWiperProfileSection _profile;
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
    private int _appliedVoltage;

    public RightWiperTestEngine(
        IServoPressTransport plc,
        IBoardCommunicationClient board,
        RightWiperProfileSection profile,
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
        var numeric = _profile.GetNumericItems()
            .ToDictionary(item => item.TestName, item => RightWiperNumericTestResult.Unfinished(item.TestName, item.Unit, item.RangeText));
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
            await WritePlcAsync(_addresses.Start, 2, cancellationToken).ConfigureAwait(false);
            started = true;

            // 主板上电后 ADB 要约 10-30 秒才能识别：PLC 启动后循环重连直到成功（连接期间同样受
            // 报警看门狗保护，单次连接异常滞留不会把工位永远困在测试中）。
            Report(T("RW_Log_WaitBoard"));
            while (true)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                if (await RunBoardCommandAsync(token => _board.ConnectAsync(token), cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                await _delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            Report(T("RW_Log_BoardReady"));

            // 正反转以施加电压的符号区分：始终把配置值取绝对值作正转、取反作反转，
            // 避免档案里电压值符号异常时两个方向都朝同一侧转（现场表现为反转不转）。
            int forwardVoltage = Math.Abs(_profile.TargetVoltageMv);
            int reverseVoltage = -forwardVoltage;
            _appliedVoltage = 0;

            // 空载优先：气缸不下降（编码器未接触，仍为空载）先分别采样正转、反转空载电流；
            // 之后再下降气缸接入外置编码器并给 PLC 负载控制信号，采样负载转速。
            // 先空载后负载可避免负载测试后电流异常把空载判定拉成 NG。
            Report(string.Format(T("RW_Log_ForwardVoltage"), forwardVoltage));
            await SetMotorVoltageAsync(forwardVoltage, cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(CurrentSettleMs), cancellationToken).ConfigureAwait(false);
            List<int> forwardCurrents = [];
            for (int i = 0; i < _profile.SampleTimes; i++)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                forwardCurrents.Add(await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false));
                if (i < _profile.SampleTimes - 1)
                {
                    await _delay(TimeSpan.FromMilliseconds(_profile.SampleIntervalMs), cancellationToken).ConfigureAwait(false);
                }
            }
            Record(_profile.ForwardNoLoadCurrent, Average(forwardCurrents));

            // 反转空载电流：此时气缸仍不下降，电机反向空载运转。
            Report(string.Format(T("RW_Log_ReverseVoltage"), reverseVoltage));
            await SetMotorVoltageAsync(reverseVoltage, cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(CurrentSettleMs), cancellationToken).ConfigureAwait(false);
            List<int> reverseCurrents = [];
            for (int i = 0; i < _profile.SampleTimes; i++)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                reverseCurrents.Add(await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false));
                if (i < _profile.SampleTimes - 1)
                {
                    await _delay(TimeSpan.FromMilliseconds(_profile.SampleIntervalMs), cancellationToken).ConfigureAwait(false);
                }
            }
            Record(_profile.ReverseNoLoadCurrent, Average(reverseCurrents));

            // 负载转速：下降气缸仅接入外置编码器（仍为空载），必须再给 PLC 负载控制信号才进入负载，
            // 否则 PLC 会卡流程；电机正转后从 PLC 读取转速（编码器接触产品后才有转速）。
            Report(T("RW_Log_HeightSpeedCylinderDown"));
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, true, cancellationToken).ConfigureAwait(false);
            Report(T("RW_Log_LoadOn"));
            await SetOutputAsync(_addresses.LoadControl, _addresses.LoadReady, true, cancellationToken).ConfigureAwait(false);
            Report(string.Format(T("RW_Log_SampleLoadSpeed"), forwardVoltage));
            await SetMotorVoltageAsync(forwardVoltage, cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(CurrentSettleMs), cancellationToken).ConfigureAwait(false);
            // 负载转速读取窗口可配置（对应旧档案 PLCLoadReadTime）：按采样间隔在窗口内连续读取后聚合。
            // 以窗口时长折算采样次数，避免依赖真实时钟导致模拟时钟下无法收敛。
            int loadSpeedSamples = Math.Max(
                1,
                (int)Math.Round(
                    _profile.LoadSpeedReadSeconds * 1000.0 / Math.Max(1.0, _profile.SampleIntervalMs),
                    MidpointRounding.AwayFromZero));
            List<double> loadSpeeds = [];
            for (int i = 0; i < loadSpeedSamples; i++)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                loadSpeeds.Add(await ReadLoadSpeedAsync(cancellationToken).ConfigureAwait(false));
                if (i < loadSpeedSamples - 1)
                {
                    await _delay(TimeSpan.FromMilliseconds(_profile.SampleIntervalMs), cancellationToken).ConfigureAwait(false);
                }
            }
            Record(_profile.LoadSpeed, Aggregate(loadSpeeds, _profile.LoadSpeedAggregation));

            // 伸出/缩回由 PLC 控制负载伺服完成，软件不驱动旋转电机：负载转速采样结束即停机停稳。
            await StopMotorAsync(cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(CurrentSettleMs), cancellationToken).ConfigureAwait(false);

            // 外摆/收回必须在电机静止时测：这两条指令执行期间主板会暂停旋转电机、结束后再恢复之前的状态，
            // 若与旋转并行，伸出会被推迟到指令结束（实测表现为该伸出时不转、该停止时才开始反转）。
            Report(T("RW_Log_SwingOut"));
            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 1, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.LayoutPauseSeconds), cancellationToken).ConfigureAwait(false);
            int layoutVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            Record(_profile.LayoutVoltage, layoutVoltage);

            Report(T("RW_Log_SwingIn"));
            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 0, cancellationToken).ConfigureAwait(false);
            // 收回过程电流只在步进电机运动期间有效：在收回到位等待窗口内尽早多次采样，取绝对值最大的一次，
            // 避免单次读取落在运动结束后得到 0。
            DateTime takebackStartedAt = _clock();
            int takebackCurrent = await SampleTakebackCurrentAsync(cancellationToken).ConfigureAwait(false);
            Record(_profile.TakebackCurrent, takebackCurrent);
            double remainingTakebackSeconds = _profile.TakebackPauseSeconds - (_clock() - takebackStartedAt).TotalSeconds;
            if (remainingTakebackSeconds > 0)
            {
                await WaitForDurationAsync(TimeSpan.FromSeconds(remainingTakebackSeconds), cancellationToken).ConfigureAwait(false);
            }
            int takebackVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            Record(_profile.TakebackVoltage, takebackVoltage);

            // 缩回高度：缩回到位并停稳后抬升气缸进拍照位（握手必须走，结果由 PLC 计算）。
            Report(T("RW_Log_HeightCylinderUpRetracted"));
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, false, cancellationToken).ConfigureAwait(false);
            await MeasureHeightAsync(Report, cancellationToken).ConfigureAwait(false);

            // 再测伸出：气缸下降后反转旋转电机使其伸出（负载正转复用为缩回）。
            Report(T("RW_Log_HeightCylinderDownRetract"));
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, true, cancellationToken).ConfigureAwait(false);

            Report(string.Format(T("RW_Log_HeightReverse"), reverseVoltage));
            await SetMotorVoltageAsync(reverseVoltage, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.HeightReverseSeconds), cancellationToken).ConfigureAwait(false);

            // 主板反向停止拖沓：先抬升气缸（反转保持旋转中），再切到正转后立即停止，最后才发测高位信号。
            Report(T("RW_Log_HeightCylinderUpExtend"));
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, false, cancellationToken).ConfigureAwait(false);
            await SetMotorVoltageAsync(forwardVoltage, cancellationToken).ConfigureAwait(false);
            await StopMotorAsync(cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(CurrentSettleMs), cancellationToken).ConfigureAwait(false);

            double extendHeight = await MeasureHeightAsync(Report, cancellationToken).ConfigureAwait(false);

            Record(_profile.HeightDiff, extendHeight);

            // 去负载后 PLC 随即断电，静态电流必须在此之前读取：读取前再补发一次停止并等停稳，确保读数准确。
            Report(T("RW_Log_StaticCurrent"));
            await StopMotorAsync(cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(CurrentSettleMs), cancellationToken).ConfigureAwait(false);
            int staticCurrent = await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false);
            Record(_profile.StaticCurrent, staticCurrent);

            Report(T("RW_Log_LoadOff"));
            await SetOutputAsync(_addresses.LoadControl, _addresses.LoadReady, false, cancellationToken).ConfigureAwait(false);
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
        bool overallOk = completed && results.All(item => item.IsOk == true);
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
            AlarmAborted: alarmAborted);
    }

    private async Task<double> ReadLoadSpeedAsync(CancellationToken cancellationToken)
    {
        float speed = await ReadPlcAsync<float>(_addresses.RotationalSpeed, cancellationToken).ConfigureAwait(false);
        return Math.Abs(speed) * _profile.SpeedCoefficient;
    }

    /// <summary>
    /// 收回过程电流采样：在收回到位等待窗口内尽早并重复读取步进电机电流，取绝对值最大的一次。
    /// 只读一次时若落在运动结束后会读到 0，多采样可显著降低漏采概率。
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

    /// <summary>
    /// 测高单次测量：给测高位信号并等到位 → 触发测高并等反馈 →
    /// 读取 PLC 已算好的结果（复用视觉角度结果地址 ZeroAngle）→ 测高位回初始位。
    /// 缩回/伸出两个极限位置各执行一次，最终结果取最后一次读取值。
    /// </summary>
    private async Task<double> MeasureHeightAsync(Action<string> report, CancellationToken cancellationToken)
    {
        report(LanguageManager.Instance["RW_Log_HeightPositionReach"]);
        await SetOutputAsync(_addresses.PhotoControl, _addresses.PhotoReady, true, cancellationToken).ConfigureAwait(false);

        report(LanguageManager.Instance["RW_Log_HeightCameraTrigger"]);
        await TriggerHeightAsync(cancellationToken).ConfigureAwait(false);
        await WaitHeightReadyAsync(cancellationToken).ConfigureAwait(false);
        double value = await ReadPlcAsync<double>(_addresses.ZeroAngle, cancellationToken).ConfigureAwait(false);

        await ResetHeightTriggerAsync(cancellationToken).ConfigureAwait(false);
        report(LanguageManager.Instance["RW_Log_HeightPositionReset"]);
        await SetOutputAsync(_addresses.PhotoControl, _addresses.PhotoReady, false, cancellationToken).ConfigureAwait(false);
        return value;
    }

    /// <summary>
    /// 触发测高：触发位靠上升沿生效，必须由软件保证每次触发都有 0→1 的边沿——
    /// 残留为 1 时先写 0 并回读确认，并清掉上一轮遗留的反馈位，避免把旧结果当成新反馈。
    /// PLC 若自复位触发位，这里的写 0 幂等；若不自复位，则保证后续轮次不会因无上升沿永久等不到反馈。
    /// </summary>
    private async Task TriggerHeightAsync(CancellationToken cancellationToken)
    {
        await EnsureHeightTriggerResetAsync(cancellationToken).ConfigureAwait(false);
        await ClearStaleReadyAsync(_addresses.HeightReady, cancellationToken).ConfigureAwait(false);
        await WritePlcAsync(_addresses.HeightTrigger, 1, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureHeightTriggerResetAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= HeightTriggerResetAttempts; attempt++)
        {
            ushort trigger = await ReadPlcAsync<ushort>(_addresses.HeightTrigger, cancellationToken).ConfigureAwait(false);
            if (trigger == 0)
            {
                return;
            }

            if (attempt == 1)
            {
                string message = string.Format(
                    LanguageManager.Instance["RW_Log_HeightTriggerStuckReset"],
                    _addresses.HeightTrigger);
                _progress(message);
                AppLogger.Warn($"[{_stationName}] {message}", "RightWiperMotor", category: LogCategory.Device);
            }

            await WritePlcAsync(_addresses.HeightTrigger, 0, cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }

        ushort remaining = await ReadPlcAsync<ushort>(_addresses.HeightTrigger, cancellationToken).ConfigureAwait(false);
        if (remaining == 0)
        {
            return;
        }

        throw new TimeoutException(string.Format(
            LanguageManager.Instance["RW_Error_HeightTriggerStuck"],
            _addresses.HeightTrigger));
    }

    /// <summary>测高完成后把触发位拉回 0：失败不影响本轮结果，下一轮触发前的复位会再次兜底。</summary>
    private async Task ResetHeightTriggerAsync(CancellationToken cancellationToken)
    {
        try
        {
            await WritePlcAsync(_addresses.HeightTrigger, 0, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.Warn(
                string.Format(LanguageManager.Instance["RW_Log_HeightTriggerResetFailed"], _stationName, ex.Message),
                "RightWiperMotor",
                category: LogCategory.Device);
        }
    }

    /// <summary>
    /// 等待测高反馈：PLC 单次测高可能耗时 10-20 秒甚至更久，不能按就绪超时判失败（会每次误报超时），
    /// 因此不设总超时；每 5 秒报一次等待进度，现场可区分“测量偏慢”与“真卡死”，
    /// 真异常由 PLC 报警/急停中止（轮询中持续检查报警位）。
    /// </summary>
    private async Task WaitHeightReadyAsync(CancellationToken cancellationToken)
    {
        DateTime startedAt = DateTime.UtcNow;
        DateTime nextReportAt = startedAt.AddSeconds(5);
        while (true)
        {
            await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            ushort ready = await ReadPlcAsync<ushort>(_addresses.HeightReady, cancellationToken).ConfigureAwait(false);
            if (ready == 1)
            {
                await WritePlcAsync(_addresses.HeightReady, 0, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (DateTime.UtcNow >= nextReportAt)
            {
                nextReportAt = nextReportAt.AddSeconds(5);
                _progress(string.Format(
                    LanguageManager.Instance["RW_Log_HeightWaitFeedback"],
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

    private async Task SetOutputAsync(
        string control,
        string ready,
        bool active,
        CancellationToken cancellationToken)
    {
        // 每个输出指令（含复位为 0）都要等 PLC ready=1 确认操作完成，再同步清零 ready，才允许下一步。
        // 等待必须有界：超时重发一次控制值（电平指令可安全重发），仍不就绪按受控失败收尾，
        // 避免 PLC 漏响应时工位永久卡在 Running（急停/报警之外没有任何可恢复出口）。
        for (int attempt = 1; ; attempt++)
        {
            await WritePlcAsync(control, (ushort)(active ? 1 : 0), cancellationToken).ConfigureAwait(false);
            if (await TryWaitUntilReadyAsync(ready, cancellationToken).ConfigureAwait(false))
            {
                await WritePlcAsync(ready, 0, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (attempt >= PlcHandshakeAttempts)
            {
                throw new TimeoutException(string.Format(
                    LanguageManager.Instance["RW_Error_PlcReadyTimeout"],
                    _station.PlcReadyTimeoutMs));
            }

            string retryMessage = string.Format(
                LanguageManager.Instance["RW_Log_PlcReadyRetry"],
                ready,
                _station.PlcReadyTimeoutMs,
                attempt,
                PlcHandshakeAttempts);
            _progress(retryMessage);
            AppLogger.Warn($"[{_stationName}] {retryMessage}", "RightWiperMotor", category: LogCategory.Device);
        }
    }

    /// <summary>有界等待 ready=1：超过 <see cref="RightWiperStationSection.PlcReadyTimeoutMs"/> 返回 false。</summary>
    private async Task<bool> TryWaitUntilReadyAsync(string readyAddress, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(_station.PlcReadyTimeoutMs);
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

    /// <summary>
    /// 每次给非零电压前都先重新发一次停止指令，再写目标电压。主板对换向/带载改值的接受不稳定，
    /// 若只在“当前有电压”时才停机，换向前最后的停止可能早已被后续交互冲掉，导致新电压不立即生效。
    /// </summary>
    private async Task SetMotorVoltageAsync(int voltage, CancellationToken cancellationToken)
    {
        if (_appliedVoltage == voltage)
        {
            return;
        }

        await StopMotorAsync(cancellationToken).ConfigureAwait(false);

        if (voltage != 0)
        {
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, voltage, cancellationToken).ConfigureAwait(false);
        }

        _appliedVoltage = voltage;
    }

    private async Task StopMotorAsync(CancellationToken cancellationToken)
    {
        await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, 0, cancellationToken).ConfigureAwait(false);
        _appliedVoltage = 0;
    }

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
        await TryCleanupAsync(token => _board.WriteInt32Async(AdbDjiRegister.RotationalVoltageControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => _board.WriteInt32Async(AdbDjiRegister.ProductLayoutControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.LoadControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CylinderControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.PhotoControl, 0, token)).ConfigureAwait(false);
        // 触发位/反馈位必须复位：中止发生在触发与反馈之间时，残留的触发位会让下一轮没有上升沿、永久等不到反馈。
        await TryCleanupAsync(token => WritePlcAsync(_addresses.HeightTrigger, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.HeightReady, 0, token)).ConfigureAwait(false);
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

    private static double Average(IReadOnlyList<int> values)
        => values.Count == 0 ? double.NaN : values.Average();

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
