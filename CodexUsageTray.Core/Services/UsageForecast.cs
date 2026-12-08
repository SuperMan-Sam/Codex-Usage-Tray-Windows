namespace CodexUsageTray.Core.Services;

/// <summary>Linear projection of a quota window: where today's pace ends up at reset.</summary>
public sealed record UsageForecast(double PercentAtReset, DateTimeOffset? ExhaustedAt)
{
    public bool RunsOut => ExhaustedAt is not null;

    /// <summary>
    /// Returns null while there is too little signal: under 1% used, or less than 10 minutes / 5% of the window elapsed.
    /// </summary>
    public static UsageForecast? Project(int usedPercent, DateTimeOffset resetsAt, int windowMinutes, DateTimeOffset now)
    {
        TimeSpan window = TimeSpan.FromMinutes(windowMinutes);
        DateTimeOffset start = resetsAt - window;
        TimeSpan elapsed = now - start;
        if (usedPercent < 1 || windowMinutes <= 0 || now >= resetsAt
            || elapsed < TimeSpan.FromMinutes(10) || elapsed < window * 0.05)
        {
            return null;
        }

        if (usedPercent >= 100)
        {
            return new UsageForecast(100, now);
        }

        double perTick = usedPercent / (double)elapsed.Ticks;
        double atReset = perTick * window.Ticks;
        if (atReset < 100)
        {
            return new UsageForecast(atReset, null);
        }

        DateTimeOffset exhaustedAt = start + TimeSpan.FromTicks((long)(100 / perTick));
        return new UsageForecast(atReset, exhaustedAt);
    }
}
