using OrderProcessing.Platform;

namespace OrderProcessing.Accounts;

/// <summary>
/// At most <see cref="AppSettings.RequestsPerMinute"/> requests of one account in one minute (SEC-008). The minute
/// starts with the first confirmed request. It is measured with the stopwatch, so a clock that is set back changes
/// nothing. Each instance of the application counts on its own (A-014).
/// </summary>
public sealed class RequestLimiter : IDisposable
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Count> _counts = [];
    private readonly TimeProvider _clock;
    private readonly long _start;
    private readonly int _limit;
    private readonly ITimer _timer;

    public RequestLimiter(TimeProvider clock, AppSettings settings)
    {
        _clock = clock;
        _start = clock.GetTimestamp();
        _limit = settings.RequestsPerMinute;
        _timer = clock.CreateTimer(_ => RemoveOld(), null, Minute, Minute);
    }

    /// <summary>A place that is taken until the request is confirmed or gives it back.</summary>
    public sealed record Place(Guid AccountId, TimeSpan CameInAt);

    /// <summary>Either a place, or the time to wait. The first refusal of a minute is marked for the audit log.</summary>
    public readonly record struct Entry(Place? Place, TimeSpan Wait, bool IsFirstRefusalOfMinute);

    public Entry TryEnter(Guid accountId)
    {
        lock (_lock)
        {
            var now = Now;
            if (!_counts.TryGetValue(accountId, out var count))
            {
                _counts[accountId] = count = new Count();
            }

            count.EndMinuteIfOver(now);
            if (count.Confirmed >= _limit)
            {
                var isFirst = !count.RefusalReported;
                count.RefusalReported = true;
                return new Entry(null, count.MinuteStart!.Value + Minute - now, isFirst);
            }

            // Places that are not confirmed yet are taken, so many requests at once cannot pass the limit.
            if (count.Confirmed + count.Unconfirmed >= _limit)
            {
                return new Entry(null, ShortWait, false);
            }

            count.Unconfirmed++;
            return new Entry(new Place(accountId, now), TimeSpan.Zero, false);
        }
    }

    /// <summary>The session was accepted. Only now the request counts, and only now it can start a minute.</summary>
    public void Confirm(Place place)
    {
        lock (_lock)
        {
            var count = _counts[place.AccountId];
            count.Unconfirmed--;
            count.EndMinuteIfOver(Now);
            if (place.CameInAt < count.LastMinuteEnd)
            {
                // It came in during a minute that is over by now. Its place was taken there, so the next minute does not count it.
                return;
            }

            count.MinuteStart ??= place.CameInAt;
            count.Confirmed++;
        }
    }

    /// <summary>The session has ended or could not be checked. The request leaves no trace.</summary>
    public void GiveBack(Place place)
    {
        lock (_lock)
        {
            _counts[place.AccountId].Unconfirmed--;
        }
    }

    public void RemoveOld()
    {
        lock (_lock)
        {
            var now = Now;
            foreach (var (accountId, count) in _counts)
            {
                count.EndMinuteIfOver(now);
                if (count is { MinuteStart: null, Unconfirmed: 0 })
                {
                    _counts.Remove(accountId);
                }
            }
        }
    }

    public void Dispose() => _timer.Dispose();

    private TimeSpan Now => _clock.GetElapsedTime(_start);

    private sealed class Count
    {
        public TimeSpan? MinuteStart { get; set; }
        public TimeSpan LastMinuteEnd { get; private set; }
        public int Confirmed { get; set; }
        public int Unconfirmed { get; set; }
        public bool RefusalReported { get; set; }

        public void EndMinuteIfOver(TimeSpan now)
        {
            if (MinuteStart is { } start && now - start >= Minute)
            {
                LastMinuteEnd = start + Minute;
                MinuteStart = null;
                Confirmed = 0;
                RefusalReported = false;
            }
        }
    }
}
