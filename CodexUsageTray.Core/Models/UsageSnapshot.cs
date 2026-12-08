namespace CodexUsageTray.Core.Models;

public sealed record UsageSnapshot(
    string RemainingText,
    string UsedText,
    string ResetText,
    int? PercentRemaining,
    DateTimeOffset CapturedAt,
    UsageStatus Status)
{
    public UsageLimitSnapshot? FiveHourLimit { get; init; }

    public UsageLimitSnapshot? WeeklyLimit { get; init; }

    public string Source { get; init; } = "web";

    public string? AccountKey { get; init; }

    public string? RefreshError { get; init; }

    public DateTimeOffset? LastAttemptAt { get; init; }

    public IReadOnlyList<UsageBucket> Buckets { get; init; } = Array.Empty<UsageBucket>();

    public long? AccountLifetimeTokens { get; init; }

    public bool HasLimits => FiveHourLimit is not null || WeeklyLimit is not null || Buckets.Count > 0;

    public bool IsStale(DateTimeOffset now) => RefreshError is not null || now - CapturedAt > TimeSpan.FromMinutes(10);

    public static UsageSnapshot Unknown(DateTimeOffset capturedAt, string message = "Usage unavailable")
    {
        return new UsageSnapshot(message, string.Empty, string.Empty, null, capturedAt, UsageStatus.Unknown);
    }
}
