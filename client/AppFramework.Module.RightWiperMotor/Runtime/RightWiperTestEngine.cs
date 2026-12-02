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
        Action<string>? progress = null)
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
        string? error = null;

        void Report(string message)
        {
            messages.Add(message);
            _progress(message);
        }

        string T(string key) => LanguageManager.Instance[key];

        try
        {
            Report(T("RW_Log_WriteStart"));
            await WritePlcAsync(_addresses.Start, 2, cancellationToken).ConfigureAwait(false);
            started = true;

            // 主板上电后 ADB 要约 10-30 秒才能识别：PLC 启动后循环重连直到成功，
            // 期间 PLC 报警立即中止（与老程序 StateScan 一致，不设超时，由取消令牌兜底）。
            Report(T("RW_Log_WaitBoard"));
            while (true)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                if (await _board.ConnectAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                await _delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            Report(T("RW_Log_BoardReady"));

            // 正转：先启动电机，再下降气缸让外置编码器接触产品（PLC 转速依赖编码器被带动），
            // 然后按次数/间隔采样负载转速与正转空载电流，完成后停转并抬升气缸。
            Report(string.Format(T("RW_Log_ForwardVoltage"), _profile.TargetVoltageMv));
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, _profile.TargetVoltageMv, cancellationToken).ConfigureAwait(false);
            Report(T("RW_Log_HeightSpeedCylinderDown"));
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, true, cancellationToken).ConfigureAwait(false);
            List<double> loadSpeeds = [];
            List<int> forwardCurrents = [];
            for (int i = 0; i < _profile.SampleTimes; i++)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                loadSpeeds.Add(await ReadLoadSpeedAsync(cancellationToken).ConfigureAwait(false));
                forwardCurrents.Add(await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false));
                if (i < _profile.SampleTimes - 1)
                {
                    await _delay(TimeSpan.FromMilliseconds(_profile.SampleIntervalMs), cancellationToken).ConfigureAwait(false);
                }
            }
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, 0, cancellationToken).ConfigureAwait(false);
            Report(T("RW_Log_HeightSpeedCylinderUp"));
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, false, cancellationToken).ConfigureAwait(false);
            numeric[_profile.LoadSpeed.TestName] = _profile.LoadSpeed.Judge(Aggregate(loadSpeeds, _profile.LoadSpeedAggregation));
            numeric[_profile.ForwardNoLoadCurrent.TestName] = _profile.ForwardNoLoadCurrent.Judge(Average(forwardCurrents));

            // 反转：反向电压下采样反转空载电流。
            Report(string.Format(T("RW_Log_ReverseVoltage"), _profile.TargetVoltageMv));
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, -_profile.TargetVoltageMv, cancellationToken).ConfigureAwait(false);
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
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, 0, cancellationToken).ConfigureAwait(false);
            numeric[_profile.ReverseNoLoadCurrent.TestName] = _profile.ReverseNoLoadCurrent.Judge(Average(reverseCurrents));

            Report(T("RW_Log_StaticCurrent"));
            int staticCurrent = await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false);
            numeric[_profile.StaticCurrent.TestName] = _profile.StaticCurrent.Judge(staticCurrent);

            Report(T("RW_Log_SwingOut"));
            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 1, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.LayoutPauseSeconds), cancellationToken).ConfigureAwait(false);
            int layoutVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            numeric[_profile.LayoutVoltage.TestName] = _profile.LayoutVoltage.Judge(layoutVoltage);

            Report(T("RW_Log_SwingIn"));
            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 0, cancellationToken).ConfigureAwait(false);
            int takebackCurrent = await ReadBoardAsync(AdbDjiRegister.SteppingMotorSwingsOutCurrent, cancellationToken).ConfigureAwait(false);
            numeric[_profile.TakebackCurrent.TestName] = _profile.TakebackCurrent.Judge(takebackCurrent);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.TakebackPauseSeconds), cancellationToken).ConfigureAwait(false);
            int takebackVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            numeric[_profile.TakebackVoltage.TestName] = _profile.TakebackVoltage.Judge(takebackVoltage);

            // 测高：正转固定时长伸出 → 给 PLC 信号等 OK → 反转固定时长缩回 → 给信号等 OK → 读高度。
            // 触发/反馈/结果复用原视觉拍照、视觉 OK、视觉角度地址。
            Report(T("RW_Log_HeightForward"));
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, _profile.TargetVoltageMv, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.HeightForwardSeconds), cancellationToken).ConfigureAwait(false);
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, 0, cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_HeightExtendSignal"));
            await TriggerHeightAsync(cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_HeightReverse"));
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, -_profile.TargetVoltageMv, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.HeightReverseSeconds), cancellationToken).ConfigureAwait(false);
            await WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, 0, cancellationToken).ConfigureAwait(false);

            Report(T("RW_Log_HeightRetractSignal"));
            await TriggerHeightAsync(cancellationToken).ConfigureAwait(false);
            double height = await ReadPlcAsync<double>(_addresses.HeightValue, cancellationToken).ConfigureAwait(false);
            numeric[_profile.HeightDiff.TestName] = _profile.HeightDiff.Judge(height);

            await WritePlcAsync(_addresses.Start, 0, cancellationToken).ConfigureAwait(false);
            completed = true;
        }
        catch (OperationCanceledException)
        {
            error = T("RW_Error_TestCancelled");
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
            messages.ToArray());
    }

    private async Task<double> ReadLoadSpeedAsync(CancellationToken cancellationToken)
    {
        float speed = await ReadPlcAsync<float>(_addresses.RotationalSpeed, cancellationToken).ConfigureAwait(false);
        return Math.Abs(speed) / 500.0 * 60.0;
    }

    private async Task TriggerHeightAsync(CancellationToken cancellationToken)
    {
        await WritePlcAsync(_addresses.HeightTrigger, 1, cancellationToken).ConfigureAwait(false);
        await WaitUntilReadyAsync(_addresses.HeightReady, cancellationToken).ConfigureAwait(false);
        await WritePlcAsync(_addresses.HeightReady, 0, cancellationToken).ConfigureAwait(false);
    }

    private async Task SetOutputAsync(
        string control,
        string ready,
        bool active,
        CancellationToken cancellationToken)
    {
        await WritePlcAsync(control, (ushort)(active ? 1 : 0), cancellationToken).ConfigureAwait(false);
        if (active)
        {
            await WaitUntilReadyAsync(ready, cancellationToken).ConfigureAwait(false);
            await WritePlcAsync(ready, 0, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitUntilReadyAsync(string readyAddress, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(_station.PlcReadyTimeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
            ushort ready = await ReadPlcAsync<ushort>(readyAddress, cancellationToken).ConfigureAwait(false);
            if (ready == 1)
            {
                return;
            }

            await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(string.Format(
            LanguageManager.Instance["RW_Error_PlcReadyTimeout"],
            _station.PlcReadyTimeoutMs));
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
            throw new InvalidOperationException(LanguageManager.Instance["RW_Error_PlcAlarm"]);
        }
    }

    private Task WriteBoardAsync(AdbDjiRegister register, int value, CancellationToken cancellationToken)
        => _board.WriteInt32Async(register, value, cancellationToken);

    private Task<int> ReadBoardAsync(AdbDjiRegister register, CancellationToken cancellationToken)
        => _board.ReadInt32Async(register, cancellationToken);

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

        await TryCleanupAsync(token => WriteBoardAsync(AdbDjiRegister.RotationalVoltageControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.LoadControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.CylinderControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.PhotoControl, 0, token)).ConfigureAwait(false);
        await TryCleanupAsync(token => WritePlcAsync(_addresses.HeightReady, 0, token)).ConfigureAwait(false);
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
