using System.Security.Cryptography;
using System.Text;
using OrderProcessing.Platform;

namespace OrderProcessing.Accounts;

public enum SignInOutcome
{
    /// <summary>The session is saved.</summary>
    Success,

    /// <summary>The password was checked and is wrong, or the name is unknown.</summary>
    Failure,

    /// <summary>The password could not be checked, or the session could not be saved. This counts nowhere.</summary>
    NotChecked,
}

/// <summary>
/// Limits for sign-in and sign-up (SEC-014). Names and addresses stay in memory only and are removed 15 minutes after
/// their last attempt (A-012). All times come from the stopwatch, so a clock that is set back cannot make a limit longer.
/// </summary>
public sealed class SignInLimiter : IDisposable
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TimeBetweenChecks = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CleaningInterval = TimeSpan.FromMinutes(1);
    private const int LongestName = 50;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, NameState> _names = [];
    private readonly Dictionary<string, SourceState> _sources = [];
    private readonly Dictionary<string, Attempts> _signUps = [];
    private readonly TimeProvider _clock;
    private readonly long _start;
    private readonly AppSettings _settings;
    private readonly ITimer _timer;

    public SignInLimiter(TimeProvider clock, AppSettings settings)
    {
        _clock = clock;
        _start = clock.GetTimestamp();
        _settings = settings;
        _timer = clock.CreateTimer(_ => RemoveOld(), null, CleaningInterval, CleaningInterval);
    }

    /// <summary>
    /// Takes a place for one check of a password. Null means: allowed, and <see cref="End"/> must follow. Otherwise the
    /// time to wait. Checks that are still running take a place, so many guesses at the same moment cannot all pass.
    /// </summary>
    public TimeSpan? TryBegin(string name, string source)
    {
        lock (_lock)
        {
            var now = Now;
            var nameKey = KeyOf(name);
            var nameState = _names.GetValueOrDefault(nameKey) ?? new NameState();
            var sourceState = GetOrAdd(_sources, source);
            nameState.LastAttempt = now;
            sourceState.LastAttempt = now;

            var wait = Longer(Longer(WaitForName(nameState, now), WaitAfterSuccesses(nameState, now)), WaitForSource(sourceState, now));
            if (wait is null)
            {
                // Only an allowed attempt keeps its name. Otherwise a refused source could fill the memory with new names.
                _names[nameKey] = nameState;
                nameState.Running++;
                sourceState.Running++;
            }

            return wait;
        }
    }

    /// <summary>Ends an allowed attempt and tells whether a limit has just begun.</summary>
    public bool End(string name, string source, SignInOutcome outcome)
    {
        lock (_lock)
        {
            var now = Now;
            var nameState = _names[KeyOf(name)];
            var sourceState = _sources[source];
            nameState.Running--;
            sourceState.Running--;
            // The limits count from here and not from the begin of the check, so the states must live as long as they do.
            nameState.LastAttempt = now;
            sourceState.LastAttempt = now;

            switch (outcome)
            {
                case SignInOutcome.Success:
                    // The count of the source stays: one right password must not open the way for more guesses.
                    nameState.Clear();
                    nameState.Successes.ForgetBefore(now - Window);
                    nameState.Successes.Enqueue(now);
                    return nameState.Successes.Count >= _settings.SignInsPerUserName;
                case SignInOutcome.Failure:
                    var nameLimitBegan = AddFailure(nameState, now);
                    var sourceLimitBegan = AddFailure(sourceState, now);
                    return nameLimitBegan || sourceLimitBegan;
                default:
                    return false;
            }
        }
    }

    /// <summary>Counts one sign-up request of a source. Null means: allowed. Otherwise the time to wait.</summary>
    public TimeSpan? TrySignUp(string source)
    {
        lock (_lock)
        {
            var now = Now;
            var attempts = GetOrAdd(_signUps, source);
            attempts.LastAttempt = now;
            attempts.Times.ForgetBefore(now - Window);
            if (attempts.Times.Count >= _settings.SignUpsPerSource)
            {
                return attempts.Times.Peek() + Window - now;
            }

            attempts.Times.Enqueue(now);
            return null;
        }
    }

    public void RemoveOld()
    {
        lock (_lock)
        {
            var border = Now - Window;
            RemoveOld(_names, border);
            RemoveOld(_sources, border);
            RemoveOld(_signUps, border);
        }
    }

    public void Dispose() => _timer.Dispose();

    private TimeSpan Now => _clock.GetElapsedTime(_start);

    private TimeSpan? WaitForName(NameState state, TimeSpan now)
    {
        if (state.IsLimited && now - state.LastFailure >= Window)
        {
            state.Clear();
        }

        if (!state.IsLimited)
        {
            state.Times.ForgetBefore(now - Window);
            return state.Times.Count + state.Running >= _settings.SignInFailuresPerUserName ? ShortWait : null;
        }

        var nextCheck = state.LastFailure + TimeBetweenChecks;
        if (now < nextCheck)
        {
            return nextCheck - now;
        }

        return state.Running > 0 ? ShortWait : null;
    }

    /// <summary>
    /// Only right passwords start this limit, so nobody can shut out somebody else. A refused attempt does not make it longer.
    /// Checks that are still running take a place for a moment, because nobody knows yet how they end.
    /// </summary>
    private TimeSpan? WaitAfterSuccesses(NameState state, TimeSpan now)
    {
        state.Successes.ForgetBefore(now - Window);
        if (state.Successes.Count >= _settings.SignInsPerUserName)
        {
            return state.Successes.Peek() + Window - now;
        }

        return state.Successes.Count + state.Running >= _settings.SignInsPerUserName ? ShortWait : null;
    }

    private TimeSpan? WaitForSource(SourceState state, TimeSpan now)
    {
        if (now < state.RefusedUntil)
        {
            return state.RefusedUntil - now;
        }

        state.Times.ForgetBefore(now - Window);
        return state.Times.Count + state.Running >= _settings.SignInFailuresPerSource ? ShortWait : null;
    }

    /// <summary>A name that has reached its limit stays limited until 15 minutes pass without a failure.</summary>
    private bool AddFailure(NameState state, TimeSpan now)
    {
        state.LastFailure = now;
        if (state.IsLimited)
        {
            return false;
        }

        state.Times.ForgetBefore(now - Window);
        state.Times.Enqueue(now);
        state.IsLimited = state.Times.Count >= _settings.SignInFailuresPerUserName;
        return state.IsLimited;
    }

    private bool AddFailure(SourceState state, TimeSpan now)
    {
        state.Times.ForgetBefore(now - Window);
        state.Times.Enqueue(now);
        if (state.Times.Count < _settings.SignInFailuresPerSource)
        {
            return false;
        }

        state.Times.Clear();
        state.RefusedUntil = now + Window;
        return true;
    }

    /// <summary>A name longer than every real one is kept as a hash, so that nobody can fill the memory with names.</summary>
    private static string KeyOf(string name)
    {
        var key = name.ToLowerInvariant();
        return key.Length <= LongestName ? key : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    private static TimeSpan? Longer(TimeSpan? first, TimeSpan? second) =>
        first is null || second > first ? second : first;

    private static T GetOrAdd<T>(Dictionary<string, T> states, string key)
        where T : Attempts, new()
    {
        if (!states.TryGetValue(key, out var state))
        {
            states[key] = state = new T();
        }

        return state;
    }

    private static void RemoveOld<T>(Dictionary<string, T> states, TimeSpan border)
        where T : Attempts
    {
        foreach (var (key, state) in states)
        {
            if (state.Running == 0 && state.LastAttempt <= border)
            {
                states.Remove(key);
            }
        }
    }

    private class Attempts
    {
        /// <summary>The failures, or the sign-ups, that still count.</summary>
        public Times Times { get; } = new();
        public int Running { get; set; }
        public TimeSpan LastAttempt { get; set; }
    }

    /// <summary>Times in their order, the oldest one first.</summary>
    private sealed class Times : Queue<TimeSpan>
    {
        public void ForgetBefore(TimeSpan border)
        {
            while (TryPeek(out var oldest) && oldest <= border)
            {
                Dequeue();
            }
        }
    }

    private sealed class NameState : Attempts
    {
        public bool IsLimited { get; set; }
        public TimeSpan LastFailure { get; set; }
        public Times Successes { get; } = new();

        /// <summary>Forgets the failures.</summary>
        public void Clear()
        {
            Times.Clear();
            IsLimited = false;
        }
    }

    private sealed class SourceState : Attempts
    {
        public TimeSpan RefusedUntil { get; set; }
    }
}
