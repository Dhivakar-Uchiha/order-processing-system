using Microsoft.Extensions.Time.Testing;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>
/// A clock that only the test moves. <see cref="Advance"/> moves clock and stopwatch together. <see cref="MoveClockOnly"/>
/// is somebody who sets the clock of the computer. It also counts the timers that fire once, which are those of the job.
/// </summary>
public sealed class TestClock : TimeProvider
{
    /// <summary>10:00:00 UTC on an invented day.</summary>
    public static readonly DateTimeOffset TenOClock = new(2027, 1, 4, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _inner;
    private readonly Lock _lock = new();
    private readonly List<DateTimeOffset> _dueTimes = [];
    private TimeSpan _offset;
    private int _created;
    private int _fired;

    public TestClock(DateTimeOffset? start = null)
    {
        _inner = new FakeTimeProvider(start ?? TenOClock);
    }

    /// <summary>How many timers that fire once were created, and how many of them have fired.</summary>
    public int TimersCreated => Volatile.Read(ref _created);

    public int TimersFired => Volatile.Read(ref _fired);

    public override long TimestampFrequency => _inner.TimestampFrequency;

    public DateTime UtcNow => GetUtcNow().UtcDateTime;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
        {
            return _inner.GetUtcNow() + _offset;
        }
    }

    public override long GetTimestamp() => _inner.GetTimestamp();

    public void Advance(TimeSpan time) => _inner.Advance(time);

    public void AdvanceSeconds(double seconds) => Advance(TimeSpan.FromSeconds(seconds));

    /// <summary>Moves the clock to a time of this day, for example 10:04:59. Never back.</summary>
    public void AdvanceTo(int hour, int minute, int second)
    {
        var target = new DateTimeOffset(GetUtcNow().Date, TimeSpan.Zero) + new TimeSpan(hour, minute, second);
        Advance(target - GetUtcNow());
    }

    public void MoveClockOnly(TimeSpan time)
    {
        lock (_lock)
        {
            _offset += time;
        }
    }

    /// <summary>The time until the next timer that fires once, measured by the stopwatch, or null if there is none.</summary>
    public TimeSpan? UntilNextTimer
    {
        get
        {
            lock (_lock)
            {
                return _dueTimes.Count == 0 ? null : _dueTimes.Min() - _inner.GetUtcNow();
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (period != Timeout.InfiniteTimeSpan || dueTime == Timeout.InfiniteTimeSpan)
        {
            return _inner.CreateTimer(callback, state, dueTime, period);
        }

        var timer = new OneShot(this, _inner.GetUtcNow() + dueTime);
        timer.Inner = _inner.CreateTimer(
            inner =>
            {
                timer.Forget();
                Interlocked.Increment(ref _fired);
                callback(inner);
            },
            state, dueTime, period);
        // Only now, because the test moves the clock as soon as it sees the due time.
        timer.Remember();
        Interlocked.Increment(ref _created);
        return timer;
    }

    private sealed class OneShot(TestClock clock, DateTimeOffset due) : ITimer
    {
        private bool _isRemembered;
        private bool _isOver;

        public ITimer? Inner { get; set; }

        public void Remember()
        {
            lock (clock._lock)
            {
                // A timer that is due at once has already fired.
                if (!_isOver)
                {
                    _isRemembered = true;
                    clock._dueTimes.Add(due);
                }
            }
        }

        public void Forget()
        {
            lock (clock._lock)
            {
                _isOver = true;
                if (_isRemembered)
                {
                    _isRemembered = false;
                    clock._dueTimes.Remove(due);
                }
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) =>
            throw new NotSupportedException("The job never changes a timer.");

        public void Dispose()
        {
            Forget();
            Inner?.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Forget();
            return Inner?.DisposeAsync() ?? ValueTask.CompletedTask;
        }
    }
}
