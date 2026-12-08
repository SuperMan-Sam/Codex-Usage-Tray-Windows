namespace CodexUsageTray.Core.Services.LiveSpeed;

/// <summary>The current output speed of one client.</summary>
public sealed record LiveOutputSpeed(string Client, double TokensPerSecond, DateTimeOffset At);

/// <summary>Collects finished responses and turns each client's recent ones into a "current speed" figure.</summary>
public sealed class OutputSpeedMeter
{
    /// <summary>Replies this short are mostly waiting for the first token, so they only count when nothing longer finished.</summary>
    public const int ShortResponseTokens = 64;

    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);
    private readonly List<ResponseSpeed> _responses = [];

    public void Add(ResponseSpeed response)
    {
        _responses.Add(response);
        DateTimeOffset cutoff = response.CompletedAt - Retention;
        _responses.RemoveAll(item => item.CompletedAt < cutoff);
    }

    /// <summary>
    /// One figure per client that answered within <paramref name="staleAfter"/>, ordered by client name: output tokens over
    /// response time for that client's responses in the <paramref name="window"/> before its latest one.
    /// </summary>
    public IReadOnlyList<LiveOutputSpeed> Current(DateTimeOffset now, TimeSpan window, TimeSpan staleAfter)
    {
        List<LiveOutputSpeed> speeds = [];
        foreach (IGrouping<string, ResponseSpeed> client in _responses.GroupBy(item => item.Client).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            DateTimeOffset latest = client.Max(item => item.CompletedAt);
            if (now - latest > staleAfter)
            {
                continue;
            }

            List<ResponseSpeed> recent = client.Where(item => item.CompletedAt >= latest - window).ToList();
            List<ResponseSpeed> counted = recent.Any(item => item.OutputTokens >= ShortResponseTokens)
                ? recent.Where(item => item.OutputTokens >= ShortResponseTokens).ToList()
                : recent;
            double seconds = counted.Sum(item => item.Duration.TotalSeconds);
            if (seconds > 0)
            {
                speeds.Add(new LiveOutputSpeed(client.Key, counted.Sum(item => item.OutputTokens) / seconds, latest));
            }
        }

        return speeds;
    }
}
