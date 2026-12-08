using System.Globalization;
using System.Text.Json;
using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services;

public static class CodexRateLimitsParser
{
    public static UsageSnapshot Parse(JsonElement result, DateTimeOffset now, string? accountKey = null)
    {
        List<UsageBucket> buckets = [];
        if (result.ValueKind != JsonValueKind.Object) { return UsageSnapshot.Unknown(now) with { Source = "app-server", AccountKey = accountKey, RefreshError = "ParseError", LastAttemptAt = now }; }
        if (result.TryGetProperty("rateLimitsByLimitId", out JsonElement byId) && byId.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty bucket in byId.EnumerateObject())
            {
                AddBucket(buckets, bucket.Name, bucket.Value);
            }
        }

        if (buckets.Count == 0 && result.TryGetProperty("rateLimits", out JsonElement legacy) && legacy.ValueKind == JsonValueKind.Object)
        {
            AddBucket(buckets, StringValue(legacy, "limitId") ?? "codex", legacy);
        }

        UsageBucket? shared = buckets.FirstOrDefault(bucket => bucket.Id == "codex");
        UsageLimitSnapshot? fiveHour = shared?.Windows.FirstOrDefault(window => window.WindowMinutes == 300);
        UsageLimitSnapshot? weekly = shared?.Windows.FirstOrDefault(window => window.WindowMinutes == 10080);
        int? remaining = shared?.Windows.Select(window => (int?)window.PercentRemaining).Min();
        return new UsageSnapshot(string.Empty, string.Empty, string.Empty, remaining, now,
            buckets.Count == 0 ? UsageStatus.Unknown : remaining == 0 ? UsageStatus.LimitReached : UsageStatus.Available)
        {
            Source = "app-server",
            AccountKey = accountKey,
            FiveHourLimit = fiveHour,
            WeeklyLimit = weekly,
            Buckets = buckets,
            LastAttemptAt = now,
            RefreshError = buckets.Count == 0 ? "ParseError" : null,
        };
    }

    private static void AddBucket(List<UsageBucket> buckets, string id, JsonElement bucket)
    {
        if (bucket.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        List<UsageLimitSnapshot> windows = [];
        foreach (string key in new[] { "primary", "secondary" })
        {
            if (!bucket.TryGetProperty(key, out JsonElement window) || window.ValueKind != JsonValueKind.Object
                || !window.TryGetProperty("usedPercent", out JsonElement used) || used.ValueKind != JsonValueKind.Number || !used.TryGetDouble(out double percent)
                || !double.IsFinite(percent) || percent < 0 || percent > 100
                || !window.TryGetProperty("windowDurationMins", out JsonElement duration) || duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out int minutes) || minutes <= 0)
            {
                continue;
            }

            DateTimeOffset? reset = null;
            if (window.TryGetProperty("resetsAt", out JsonElement resetsAt) && resetsAt.ValueKind == JsonValueKind.Number && resetsAt.TryGetInt64(out long seconds)
                && seconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds() && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }

            windows.Add(new UsageLimitSnapshot(key, (int)Math.Round(100 - percent), reset?.ToString("g", CultureInfo.CurrentCulture) ?? string.Empty)
            {
                ResetsAt = reset,
                WindowMinutes = minutes,
            });
        }

        if (windows.Count > 0)
        {
            buckets.Add(new UsageBucket(id, StringValue(bucket, "limitName") ?? id, windows));
        }
    }

    private static string? StringValue(JsonElement value, string key) =>
        value.TryGetProperty(key, out JsonElement item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
}
