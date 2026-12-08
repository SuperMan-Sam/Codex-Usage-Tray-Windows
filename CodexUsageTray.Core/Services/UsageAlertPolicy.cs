using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services;

public sealed record UsageAlert(string Bucket, int WindowMinutes, int Remaining, bool Recovered);

public sealed class UsageAlertPolicy
{
    private readonly Dictionary<string, int> _previous = new();
    private readonly HashSet<string> _announced = [];
    private readonly Dictionary<string, DateTimeOffset> _lastAlert = new();

    public IReadOnlyList<UsageAlert> Evaluate(UsageSnapshot snapshot, DateTimeOffset now)
    {
        if (!snapshot.HasLimits || snapshot.IsStale(now)) { return Array.Empty<UsageAlert>(); }
        List<UsageAlert> alerts = [];
        IEnumerable<UsageBucket> buckets = snapshot.Buckets.Count > 0 ? snapshot.Buckets :
            new[] { new UsageBucket("codex", "Codex", new[] { snapshot.FiveHourLimit, snapshot.WeeklyLimit }.OfType<UsageLimitSnapshot>().ToArray()) };
        foreach (UsageBucket bucket in buckets)
        {
            foreach (UsageLimitSnapshot window in bucket.Windows)
            {
                int minutes = window.WindowMinutes ?? (ReferenceEquals(window, snapshot.WeeklyLimit) ? 10080 : 300);
                string key = $"{snapshot.Source}:{snapshot.AccountKey}:{bucket.Id}:{minutes}";
                bool hadPrevious = _previous.TryGetValue(key, out int previous);
                _previous[key] = window.PercentRemaining;
                bool recovered = hadPrevious && previous <= 20 && window.PercentRemaining > 20;
                int level = window.PercentRemaining <= 10 ? 10 : window.PercentRemaining <= 20 ? 20 : 0;
                bool crossed = hadPrevious && level != 0 && previous > level;
                if (!recovered && !crossed) { continue; }
                string cycle = UsageResetTimeFormatter.TryGetResetTime(window, snapshot.CapturedAt, out DateTimeOffset reset)
                    ? (reset.ToUnixTimeSeconds() / 60).ToString(System.Globalization.CultureInfo.InvariantCulture) : window.ResetText;
                string notice = $"{key}:{cycle}:{(recovered ? "recovered" : level)}";
                string cooldownKey = $"{key}:{(recovered ? "recovered" : level)}";
                if (_announced.Contains(notice) || (_lastAlert.TryGetValue(cooldownKey, out DateTimeOffset last) && now - last < TimeSpan.FromMinutes(15))) { continue; }
                _announced.Add(notice);
                _lastAlert[cooldownKey] = now;
                alerts.Add(new UsageAlert(bucket.Name, minutes, window.PercentRemaining, recovered));
            }
        }

        return alerts;
    }
}
