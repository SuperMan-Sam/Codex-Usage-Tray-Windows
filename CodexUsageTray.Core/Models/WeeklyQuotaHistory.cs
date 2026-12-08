namespace CodexUsageTray.Core.Models;

public sealed record WeeklyQuotaHistory(
    decimal TotalUsedPercent,
    int CycleCount,
    DateTimeOffset? FirstObservedAt,
    DateTimeOffset? LastObservedAt)
{
    public IReadOnlyList<WeeklyQuotaCycle> Cycles { get; init; } = Array.Empty<WeeklyQuotaCycle>();
    public static WeeklyQuotaHistory Empty { get; } = new(0, 0, null, null);

    public decimal EquivalentWeeks => TotalUsedPercent / 100;

    public bool HasData => CycleCount > 0;
}
