namespace CodexUsageTray.Core.Models;

public sealed record WeeklyQuotaSample(
    long ResetsAt,
    decimal UsedPercent,
    DateTimeOffset FirstObservedAt,
    DateTimeOffset LastObservedAt);
