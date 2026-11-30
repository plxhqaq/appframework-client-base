using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

public sealed class RightWiperTestEngine
{
    private const int WriteSettleMs = 800;
    private const int ReadSettleMs = 500;
    private const int SpecialSettleMs = 1000;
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
        List<int> hallSequence = [];
        var numeric = _profile.GetNumericItems()
            .ToDictionary(item => item.TestName, item => RightWiperNumericTestResult.Unfinished(item.TestName, item.Unit, item.RangeText));
        bool? rotationDirectionPassed = null;
        int? rotationDirectionRaw = null;
        bool? takebackHallPassed = null;
        bool started = false;
        bool completed = false;
        string? error = null;

        void Report(string message)
        {
            messages.Add(message);
            _progress(message);
        }

        try
        {
            Report("写入 PLC 启动信号");
            await WritePlcAsync(_addresses.Start, 2, cancellationToken).ConfigureAwait(false);
            started = true;

            Report("连接主板");
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(_station.AdbCommandTimeoutMs ?? 5000);
                bool connected = await _board.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
                if (!connected)
                {
                    throw new InvalidOperationException("未找到可用的 ADB 主板设备");
                }
            }

            Report("设置第一转速并采集闭环空载");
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
            numeric[_profile.ClosedLoopCurrent.TestName] = _profile.ClosedLoopCurrent.Judge(closedLoopCurrent);
            numeric[_profile.ClosedLoopSpeed.TestName] = _profile.ClosedLoopSpeed.Judge(closedLoopSpeed);

            Report("设置第二转速并等待 PLC 空载读取");
            await WriteBoardAsync(AdbDjiRegister.OutputTerminalRotationalSpeedControl, _profile.SecondSpeed, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.PlcUnloadReadSeconds), cancellationToken).ConfigureAwait(false);

            Report("切换气缸并加载");
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, true, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.LoadControl, _addresses.LoadReady, true, cancellationToken).ConfigureAwait(false);

            Report("采集负载转速、旋向、电流和霍尔序列");
            List<double> loadSpeeds = [];
            DateTime loadDeadline = DateTime.UtcNow.AddSeconds(_profile.PlcLoadReadSeconds);
            while (DateTime.UtcNow < loadDeadline)
            {
                await ThrowIfAlarmAsync(cancellationToken).ConfigureAwait(false);
                float speed = await ReadPlcAsync<float>(_addresses.RotationalSpeed, cancellationToken).ConfigureAwait(false);
                loadSpeeds.Add(Math.Abs(speed) / 500.0 * 60.0);
                ushort direction = await ReadPlcAsync<ushort>(_addresses.RotationDirection, cancellationToken).ConfigureAwait(false);
                rotationDirectionRaw = direction;
                rotationDirectionPassed = direction == _profile.ExpectedRotationDirection;
                await _delay(TimeSpan.FromMilliseconds(PollIntervalMs), cancellationToken).ConfigureAwait(false);
            }

            TrimExtremes(loadSpeeds);
            double loadSpeed = Aggregate(loadSpeeds, _profile.LoadSpeedAggregation);
            int loadCurrent = await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false);
            numeric[_profile.LoadCurrent.TestName] = _profile.LoadCurrent.Judge(loadCurrent);
            numeric[_profile.LoadSpeed.TestName] = _profile.LoadSpeed.Judge(loadSpeed);
            await CollectHallSequenceAsync(hallSequence, stopWhenZero: true, cancellationToken).ConfigureAwait(false);

            Report("停止电机并卸载");
            await WriteBoardAsync(AdbDjiRegister.OutputTerminalRotationalSpeedControl, 0, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.LoadControl, _addresses.LoadReady, false, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.CylinderControl, _addresses.CylinderReady, false, cancellationToken).ConfigureAwait(false);
            await SetOutputAsync(_addresses.PhotoControl, _addresses.PhotoReady, true, cancellationToken).ConfigureAwait(false);

            Report("执行外摆与收回");
            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 1, cancellationToken).ConfigureAwait(false);
            await WaitForDurationAsync(TimeSpan.FromSeconds(_profile.LayoutPauseSeconds), cancellationToken).ConfigureAwait(false);
            int layoutVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            numeric[_profile.LayoutVoltage.TestName] = _profile.LayoutVoltage.Judge(layoutVoltage);

            await WriteBoardAsync(AdbDjiRegister.ProductLayoutControl, 0, cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(ReadSettleMs), cancellationToken).ConfigureAwait(false);
            int takebackCurrent = await ReadBoardAsync(AdbDjiRegister.SteppingMotorSwingsOutCurrent, cancellationToken).ConfigureAwait(false);
            numeric[_profile.TakebackCurrent.TestName] = _profile.TakebackCurrent.Judge(takebackCurrent);
            double remainingTakeback = Math.Max(0, _profile.TakebackPauseSeconds - ReadSettleMs / 1000.0);
            await WaitForDurationAsync(TimeSpan.FromSeconds(remainingTakeback), cancellationToken).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(ReadSettleMs), cancellationToken).ConfigureAwait(false);
            int takebackVoltage = await ReadBoardAsync(AdbDjiRegister.PotentiometerVoltage, cancellationToken).ConfigureAwait(false);
            numeric[_profile.TakebackVoltage.TestName] = _profile.TakebackVoltage.Judge(takebackVoltage);
            await CollectHallSequenceAsync(hallSequence, stopWhenZero: false, cancellationToken).ConfigureAwait(false);
            takebackHallPassed = hallSequence.Count > 0
                                && hallSequence.Contains(0)
                                && hallSequence[^1] == 1;

            Report("触发拍照并读取零位角");
            await WritePlcAsync(_addresses.CameraTrigger, 1, cancellationToken).ConfigureAwait(false);
            await WaitUntilReadyAsync(_addresses.CameraReady, cancellationToken).ConfigureAwait(false);
            double zeroAngle = await ReadPlcAsync<double>(_addresses.ZeroAngle, cancellationToken).ConfigureAwait(false);
            await WritePlcAsync(_addresses.CameraReady, 0, cancellationToken).ConfigureAwait(false);
            numeric[_profile.ZeroLocationAngle.TestName] = _profile.ZeroLocationAngle.Judge(zeroAngle);

            Report("读取静态电流并完成收尾");
            int staticCurrent = await ReadBoardAsync(AdbDjiRegister.RotatingMotorCurrent, cancellationToken).ConfigureAwait(false);
            numeric[_profile.StaticCurrent.TestName] = _profile.StaticCurrent.Judge(staticCurrent);
            await SetOutputAsync(_addresses.PhotoControl, _addresses.PhotoReady, false, cancellationToken).ConfigureAwait(false);
            await WritePlcAsync(_addresses.Start, 0, cancellationToken).ConfigureAwait(false);
            completed = true;
        }
        catch (OperationCanceledException)
        {
            error = "测试已取消";
        }
        catch (Exception ex)
        {
            error = ex.Message;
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
            Report(overallOk ? "测试完成：OK" : "测试完成：NG");
        }
        else
        {
            Report(error ?? "测试未完成");
        }

        return new RightWiperTestSnapshot(
            RightWiperContext.ModuleIdValue,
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
            rotationDirectionPassed,
            rotationDirectionRaw,
            takebackHallPassed,
            hallSequence.ToArray(),
            messages.ToArray());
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

        throw new TimeoutException($"等待 PLC 就绪信号超时（{_station.PlcReadyTimeoutMs}ms）");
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
            throw new InvalidOperationException("PLC 报警，测试中止");
        }
    }

    private async Task WriteBoardAsync(AdbDjiRegister register, int value, CancellationToken cancellationToken)
        => await WithTimeoutAsync(_board.WriteInt32Async(register, value, cancellationToken), _station.AdbCommandTimeoutMs ?? 5000, cancellationToken).ConfigureAwait(false);

    private async Task<int> ReadBoardAsync(AdbDjiRegister register, CancellationToken cancellationToken)
        => await WithTimeoutAsync(_board.ReadInt32Async(register, cancellationToken), _station.AdbCommandTimeoutMs ?? 5000, cancellationToken).ConfigureAwait(false);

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

            throw new TimeoutException($"通讯命令超时（{timeoutMs}ms）");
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

            throw new TimeoutException($"通讯命令超时（{timeoutMs}ms）");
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
