namespace CodexUsageTray.Core.Models;

public sealed record TokenUsageEntry(
    string Client,
    string Model,
    string Provider,
    string SessionId,
    string? WorkspaceKey,
    string? WorkspaceLabel,
    DateTimeOffset Timestamp,
    TokenBreakdown Tokens,
    int MessageCount,
    string? Agent,
    decimal? Cost,
    string? CostSource,
    string? SourcePath)
{
    public string? CodexThreadId { get; init; }

    public string? TurnId { get; init; }

    public string? RequestedServiceTier { get; init; }

    /// <summary>Part of <see cref="TokenBreakdown.CacheWrite"/> written to Anthropic's 1-hour cache (priced higher than 5-minute writes).</summary>
    public long CacheWrite1h { get; init; }
}
