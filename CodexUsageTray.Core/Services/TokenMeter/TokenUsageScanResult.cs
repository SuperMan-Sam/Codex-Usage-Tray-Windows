using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

public sealed record TokenUsageScanResult(
    IReadOnlyList<TokenUsageEntry> Entries,
    int ScannedFileCount,
    int FailedFileCount)
{
    public long BytesRead { get; init; }
    public int IncrementalFileCount { get; init; }
    public long ElapsedMilliseconds { get; init; }
    public long WorkingSetBytes { get; init; }
    public int CachedFileCount { get; init; }

    public WeeklyQuotaHistory WeeklyQuotaHistory { get; init; } = WeeklyQuotaHistory.Empty;
}
