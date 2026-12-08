namespace CodexUsageTray.Core.Models;

public sealed record WeeklyQuotaCycle(long ResetsAt, decimal PeakUsedPercent, DateTimeOffset FirstObservedAt, DateTimeOffset LastObservedAt, int SampleCount);
