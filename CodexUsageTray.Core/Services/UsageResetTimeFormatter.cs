using System.Globalization;
using System.Text.RegularExpressions;
using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services;

public static partial class UsageResetTimeFormatter
{
    public static string FormatHoursUntilReset(UsageLimitSnapshot? limit, DateTimeOffset capturedAt)
    {
        if (!TryGetResetTime(limit, capturedAt, out DateTimeOffset resetAt))
        {
            return "--";
        }

        TimeSpan remaining = resetAt - capturedAt.ToLocalTime();
        if (remaining <= TimeSpan.Zero)
        {
            return "0h";
        }

        int hours = Math.Max(1, (int)Math.Ceiling(remaining.TotalHours));
        return string.Create(CultureInfo.InvariantCulture, $"{hours}h");
    }

    public static bool TryGetFiveHourWindow(UsageSnapshot snapshot, out TokenUsageWindow window)
    {
        window = default!;
        if (!TryGetResetTime(snapshot.FiveHourLimit, snapshot.CapturedAt, out DateTimeOffset resetAt))
        {
            return false;
        }

        window = new TokenUsageWindow(resetAt - TimeSpan.FromHours(5), resetAt);
        return true;
    }

    public static bool TryGetWeeklyWindow(UsageSnapshot snapshot, out TokenUsageWindow window)
    {
        window = default!;
        if (!TryGetResetTime(snapshot.WeeklyLimit, snapshot.CapturedAt, out DateTimeOffset resetAt))
        {
            return false;
        }

        window = new TokenUsageWindow(resetAt - TimeSpan.FromDays(7), resetAt);
        return true;
    }

    public static bool TryGetResetTime(UsageLimitSnapshot? limit, DateTimeOffset capturedAt, out DateTimeOffset resetAt)
    {
        if (limit?.ResetsAt is DateTimeOffset explicitReset)
        {
            resetAt = explicitReset;
            return true;
        }

        resetAt = default;
        try
        {
            return limit is not null
                && !string.IsNullOrWhiteSpace(limit.ResetText)
                && TryParseResetTime(limit.ResetText, capturedAt, out resetAt);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool TryParseResetTime(string resetText, DateTimeOffset capturedAt, out DateTimeOffset resetAt)
    {
        resetAt = default;
        DateTime localCapturedAt = capturedAt.LocalDateTime;
        string text = ResetPrefixRegex().Replace(resetText.Trim(), string.Empty).Trim();
        Match duration = DurationRegex().Match(text);
        if (duration.Success)
        {
            double minutes = 0;
            foreach (Match part in DurationPartRegex().Matches(text))
            {
                double value = double.Parse(part.Groups["value"].Value, CultureInfo.InvariantCulture);
                string unit = part.Groups["unit"].Value.ToLowerInvariant();
                minutes += value * (unit.StartsWith('d') ? 1440 : unit.StartsWith('h') ? 60 : 1);
            }

            if (!double.IsFinite(minutes) || minutes < 0 || minutes > TimeSpan.FromDays(8).TotalMinutes)
            {
                return false;
            }

            resetAt = capturedAt.AddMinutes(minutes);
            return true;
        }

        bool tomorrow = text.StartsWith("tomorrow ", StringComparison.OrdinalIgnoreCase);
        bool today = text.StartsWith("today ", StringComparison.OrdinalIgnoreCase);
        text = DayPrefixRegex().Replace(text, string.Empty);
        text = text.Replace(" at ", " ", StringComparison.OrdinalIgnoreCase)
            .Replace(",", "", StringComparison.Ordinal).Trim();
        if (text.StartsWith("at ", StringComparison.OrdinalIgnoreCase))
        {
            text = text[3..];
        }

        string[] timeFormats = ["H:mm", "h:mm tt", "h:mmtt"];
        DateTime localReset;
        if (DateTime.TryParseExact(text, timeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime time))
        {
            localReset = localCapturedAt.Date.Add(time.TimeOfDay);
            if (tomorrow || (!today && localReset <= localCapturedAt))
            {
                localReset = localReset.AddDays(1);
            }
        }
        else
        {
            string[] datedFormats = ["yyyy年M月d日 H:mm", "MMM d yyyy h:mm tt", "MMMM d yyyy h:mm tt", "MMM d yyyy H:mm", "MMMM d yyyy H:mm"];
            if (!DateTime.TryParseExact(text, datedFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out localReset))
            {
                string[] undatedFormats = ["yyyy MMM d h:mm tt", "yyyy MMMM d h:mm tt", "yyyy MMM d H:mm", "yyyy MMMM d H:mm"];
                if (!DateTime.TryParseExact($"{localCapturedAt.Year} {text}", undatedFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out localReset))
                {
                    return false;
                }

                if (localReset <= localCapturedAt)
                {
                    localReset = localReset.AddYears(1);
                }
            }
        }

        localReset = DateTime.SpecifyKind(localReset, DateTimeKind.Unspecified);
        if (TimeZoneInfo.Local.IsInvalidTime(localReset) || TimeZoneInfo.Local.IsAmbiguousTime(localReset))
        {
            return false;
        }

        resetAt = new DateTimeOffset(localReset, TimeZoneInfo.Local.GetUtcOffset(localReset));
        return true;
    }

    [GeneratedRegex(@"^(?:重置时间\s*[:：]|resets?\s*:?\s*(?:on\s+)?)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResetPrefixRegex();

    [GeneratedRegex(@"^(?:today|tomorrow)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DayPrefixRegex();

    [GeneratedRegex(@"^in\s+(?:\d+(?:\.\d+)?\s*(?:days?|hours?|hrs?|h|minutes?|mins?|m)\s*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"(?<value>\d+(?:\.\d+)?)\s*(?<unit>days?|hours?|hrs?|h|minutes?|mins?|m)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DurationPartRegex();
}
