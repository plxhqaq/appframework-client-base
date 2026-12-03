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
    private const int WriteSettleMs = 800;
    private const int ReadSettleMs = 500;
    private const int SpecialSettleMs = 1000;
    private const int PollIntervalMs = 100;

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
        Action<RightWiperNumericTestResult>? resultReported = null)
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
            await WritePlcAsync(_addresses.Start, 2, cancellationToken).ConfigureAwait(false);
            started = true;

            Report(T("RW_Log_WaitBoard"));
            if (!await _board.ConnectAsync(cancellationToken).ConfigureAwait(false))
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
            await WritePlcAsync(_addresses.CameraTrigger, 1, cancellationToken).ConfigureAwait(false);
            await WaitUntilReadyAsync(_addresses.CameraReady, cancellationToken).ConfigureAwait(false);
            double zeroAngle = await ReadPlcAsync<double>(_addresses.ZeroAngle, cancellationToken).ConfigureAwait(false);
            await WritePlcAsync(_addresses.CameraReady, 0, cancellationToken).ConfigureAwait(false);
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
        await WritePlcAsync(control, (ushort)(active ? 1 : 0), cancellationToken).ConfigureAwait(false);
        await WaitUntilReadyAsync(ready, cancellationToken).ConfigureAwait(false);
        await WritePlcAsync(ready, 0, cancellationToken).ConfigureAwait(false);
    }

    private async Task WaitUntilReadyAsync(string readyAddress, CancellationToken cancellationToken)
    {
        // 不设超时：PLC 就绪信号可能长时间不返回，一直等待即可；由 PLC 报警信号与取消令牌兜底，不会卡死。
        while (true)
        {
            await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            ushort ready = await ReadPlcAsync<ushort>(readyAddress, cancellationToken).ConfigureAwait(false);
            if (ready == 1)
            {
                return;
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

    private Task WriteBoardAsync(AdbDjiRegister register, int value, CancellationToken cancellationToken)
        => _board.WriteInt32Async(register, value, cancellationToken);

    private Task<int> ReadBoardAsync(AdbDjiRegister register, CancellationToken cancellationToken)
        => _board.ReadInt32Async(register, cancellationToken);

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
                await action(cleanupCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        await TryCleanupAsync(token => WriteBoardAsync(AdbDjiRegister.OutputTerminalRotationalSpeedControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.LoadControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CylinderControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.PhotoControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CameraReady, 0, token)).ConfigureAwait(false);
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
