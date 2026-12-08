namespace CodexUsageTray.Core.Models;

public sealed record TokenUsageSnapshot(
    DateTimeOffset CapturedAt,
    TokenUsageRange Range,
    TokenBreakdown TotalTokens,
    decimal? KnownCost,
    int UnknownCostEntryCount,
    int MessageCount,
    int ScannedFileCount,
    int FailedFileCount,
    IReadOnlyList<TokenClientSummary> ClientSummaries,
    IReadOnlyList<TokenModelSummary> ModelSummaries,
    PricingSnapshot? Pricing,
    string Status)
{
    public IReadOnlyList<TokenUsageEntry> Entries { get; init; } = Array.Empty<TokenUsageEntry>();
    public IReadOnlyList<string> AvailableProjects { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> AvailableModels { get; init; } = Array.Empty<string>();
    public long ScanElapsedMilliseconds { get; init; }
    public long ScanBytesRead { get; init; }
    public long ScanWorkingSetBytes { get; init; }
    public int CachedFileCount { get; init; }
    public int IncrementalFileCount { get; init; }
    public double ModeCoveragePercent => CodexModeTotalTokens == 0 ? 0 : 100d * (FastModeTokens.Total + StandardModeTokens.Total) / CodexModeTotalTokens;
    public WeeklyQuotaHistory WeeklyQuotaHistory { get; init; } = WeeklyQuotaHistory.Empty;

    public TokenBreakdown FastModeTokens { get; init; } = TokenBreakdown.Empty;

    public TokenBreakdown StandardModeTokens { get; init; } = TokenBreakdown.Empty;

    public TokenBreakdown UnknownModeTokens { get; init; } = TokenBreakdown.Empty;

    public long CodexModeTotalTokens => FastModeTokens.Total + StandardModeTokens.Total + UnknownModeTokens.Total;

    public double FastModePercent => CodexModeTotalTokens == 0 ? 0 : 100d * FastModeTokens.Total / CodexModeTotalTokens;

    public TokenBreakdown FiveHourWindowTokens { get; init; } = TokenBreakdown.Empty;

    public int FiveHourWindowMessageCount { get; init; }

    public DateTimeOffset? FiveHourWindowStart { get; init; }

    public DateTimeOffset? FiveHourWindowEnd { get; init; }

    public bool HasFiveHourWindow => FiveHourWindowStart is not null && FiveHourWindowEnd is not null;

    public TokenBreakdown WeeklyWindowTokens { get; init; } = TokenBreakdown.Empty;

    public int WeeklyWindowMessageCount { get; init; }

    public DateTimeOffset? WeeklyWindowStart { get; init; }

    public DateTimeOffset? WeeklyWindowEnd { get; init; }

    public bool HasWeeklyWindow => WeeklyWindowStart is not null && WeeklyWindowEnd is not null;

    public TokenBreakdown RecentFifteenMinuteTokens { get; init; } = TokenBreakdown.Empty;

    public int RecentFifteenMinuteMessageCount { get; init; }

    public TokenBreakdown RecentHourTokens { get; init; } = TokenBreakdown.Empty;

    public int RecentHourMessageCount { get; init; }

    public IReadOnlyList<TokenTimeBucket> RecentHourBuckets { get; init; } = Array.Empty<TokenTimeBucket>();

    public IReadOnlyList<TokenTimeBucket> WeeklyWindowBuckets { get; init; } = Array.Empty<TokenTimeBucket>();

    public int ActiveCodexSessionEntryCount { get; init; }

    public DateTimeOffset? LatestCodexEntryAt { get; init; }

    public bool HasActiveCodexSession => ActiveCodexSessionEntryCount > 0;

    public IReadOnlyList<TokenWorkspaceSummary> WorkspaceSummaries { get; init; } = Array.Empty<TokenWorkspaceSummary>();

    public IReadOnlyList<TokenSessionSummary> SessionSummaries { get; init; } = Array.Empty<TokenSessionSummary>();

    /// <summary>Codex and Claude entries from the last seven days, independent of the selected range and filters.</summary>
    public IReadOnlyList<TokenUsageEntry> RecentAgentEntries { get; init; } = Array.Empty<TokenUsageEntry>();

    /// <summary>Codex and Claude usage per local day for the last 30 days, independent of the selected range.</summary>
    public IReadOnlyList<DailyClientUsage> DailyUsage { get; init; } = Array.Empty<DailyClientUsage>();

    public static TokenUsageSnapshot Empty(DateTimeOffset capturedAt, TokenUsageRange range, string status = "No token usage detected")
    {
        return new TokenUsageSnapshot(
            capturedAt,
            range,
            TokenBreakdown.Empty,
            null,
            0,
            0,
            0,
            0,
            Array.Empty<TokenClientSummary>(),
            Array.Empty<TokenModelSummary>(),
            null,
            status);
    }
}
