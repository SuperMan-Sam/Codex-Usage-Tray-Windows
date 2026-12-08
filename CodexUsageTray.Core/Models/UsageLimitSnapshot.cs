namespace CodexUsageTray.Core.Models;

public sealed record UsageLimitSnapshot(
    string Name,
    int PercentRemaining,
    string ResetText)
{
    public DateTimeOffset? ResetsAt { get; init; }

    public int? WindowMinutes { get; init; }
}
