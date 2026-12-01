using System.Diagnostics;

namespace AppFramework.Hardware.Android.Tests;

/// <summary>可同步推进单调时钟和 Task.Delay 计时器的测试 TimeProvider。</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<ManualTimer> _timers = [];
    private long _timestamp = Stopwatch.GetTimestamp();

    public override long GetTimestamp() => Volatile.Read(ref _timestamp);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ManualTimer timer = new(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        long advanceTicks = (long)(duration.TotalSeconds * Stopwatch.Frequency);

        while (true)
        {
            List<ManualTimer> dueTimers;
            lock (_sync)
            {
                _timestamp = checked(_timestamp + advanceTicks);
                advanceTicks = 0;
                dueTimers = _timers.Where(timer => timer.DueAtTimestamp <= _timestamp).ToList();
                foreach (ManualTimer timer in dueTimers)
                {
                    _timers.Remove(timer);
                    timer.ConsumeCallback();
                }
            }

            if (dueTimers.Count == 0) return;
            foreach (ManualTimer timer in dueTimers)
            {
                timer.InvokeCallback();
            }
        }
    }

    private bool ChangeTimer(ManualTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        ValidateDelay(dueTime, nameof(dueTime));
        ValidateDelay(period, nameof(period));
        lock (_sync)
        {
            _timers.Remove(timer);
            timer.SetSchedule(dueTime, period, _timestamp);
            if (timer.DueAtTimestamp is not null)
            {
                _timers.Add(timer);
            }
        }
        return true;
    }

    private void DisposeTimer(ManualTimer timer)
    {
        lock (_sync)
        {
            _timers.Remove(timer);
            timer.SetSchedule(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan, _timestamp);
        }
    }

    private void RequeueTimer(ManualTimer timer)
    {
        lock (_sync)
        {
            if (timer.DueAtTimestamp is not null && !_timers.Contains(timer))
            {
                _timers.Add(timer);
            }
        }
    }

    private static void ValidateDelay(TimeSpan value, string name)
    {
        if (value < TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period;

        internal long? DueAtTimestamp { get; private set; }

        internal void SetSchedule(TimeSpan dueTime, TimeSpan period, long now)
        {
            _period = period;
            DueAtTimestamp = dueTime == Timeout.InfiniteTimeSpan
                ? null
                : now + (long)(dueTime.TotalSeconds * Stopwatch.Frequency);
        }

        internal void ConsumeCallback()
        {
            if (_period != Timeout.InfiniteTimeSpan)
            {
                DueAtTimestamp += (long)(_period.TotalSeconds * Stopwatch.Frequency);
                owner.RequeueTimer(this);
            }
            else
            {
                DueAtTimestamp = null;
            }
        }

        internal void InvokeCallback() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => owner.ChangeTimer(this, dueTime, period);

        public void Dispose() => owner.DisposeTimer(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
