using System.Globalization;
using System.Text.Json;
using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

internal sealed class WeeklyQuotaSampleCollector
{
    private readonly Dictionary<long, WeeklyQuotaSample> _samples = new();

    public IReadOnlyList<WeeklyQuotaSample> Samples => _samples.Values.ToArray();

    public void Observe(JsonElement root, JsonElement payload)
    {
        if (!root.TryGetProperty("timestamp", out JsonElement time) || time.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(time.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset observedAt)
            || !payload.TryGetProperty("rate_limits", out JsonElement limits) || limits.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (limits.TryGetProperty("limit_id", out JsonElement id) && id.ValueKind != JsonValueKind.Null)
        {
            if (id.ValueKind != JsonValueKind.String || id.GetString() != "codex")
            {
                return;
            }
        }
        else if (limits.TryGetProperty("limit_name", out JsonElement name) && name.ValueKind != JsonValueKind.Null
            && (name.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(name.GetString())))
        {
            return;
        }

        ObserveWindow(limits, "primary", observedAt);
        ObserveWindow(limits, "secondary", observedAt);
    }

    private void ObserveWindow(JsonElement limits, string property, DateTimeOffset observedAt)
    {
        if (!limits.TryGetProperty(property, out JsonElement window) || window.ValueKind != JsonValueKind.Object
            || !window.TryGetProperty("window_minutes", out JsonElement duration) || duration.ValueKind != JsonValueKind.Number
            || !duration.TryGetInt32(out int minutes) || minutes != 10080
            || !window.TryGetProperty("resets_at", out JsonElement reset) || reset.ValueKind != JsonValueKind.Number
            || !reset.TryGetInt64(out long resetsAt)
            || !window.TryGetProperty("used_percent", out JsonElement percent) || percent.ValueKind != JsonValueKind.Number
            || !percent.TryGetDecimal(out decimal usedPercent) || usedPercent is < 0 or > 100)
        {
            return;
        }

        long observedSeconds = observedAt.ToUnixTimeSeconds();
        if (resetsAt < observedSeconds - 2 || resetsAt > observedSeconds + 604802)
        {
            return; // Expired, malformed or implausible reset timestamps are not cycles.
        }

        WeeklyQuotaSample sample = new(resetsAt, usedPercent, observedAt, observedAt);
        if (_samples.TryGetValue(resetsAt, out WeeklyQuotaSample? existing))
        {
            sample = sample with
            {
                UsedPercent = Math.Max(existing.UsedPercent, usedPercent),
                FirstObservedAt = existing.FirstObservedAt < observedAt ? existing.FirstObservedAt : observedAt,
                LastObservedAt = existing.LastObservedAt > observedAt ? existing.LastObservedAt : observedAt,
            };
        }
        _samples[resetsAt] = sample;
    }
}
