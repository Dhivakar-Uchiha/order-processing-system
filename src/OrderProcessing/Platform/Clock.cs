namespace OrderProcessing.Platform;

public static class Clock
{
    extension(TimeProvider clock)
    {
        /// <summary>The time in UTC in whole microseconds: exactly what PostgreSQL can store, so a time never changes by saving it.</summary>
        public DateTime NowUtc() => Truncate(clock.GetUtcNow().UtcDateTime, TimeSpan.TicksPerMicrosecond);

        public DateTime NowUtcInMilliseconds() => Truncate(clock.GetUtcNow().UtcDateTime, TimeSpan.TicksPerMillisecond);
    }

    private static DateTime Truncate(DateTime time, long ticks) => time.AddTicks(-(time.Ticks % ticks));
}
