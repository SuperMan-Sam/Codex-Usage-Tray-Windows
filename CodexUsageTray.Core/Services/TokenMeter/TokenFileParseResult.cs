using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

public sealed record TokenFileParseResult(
    IReadOnlyList<TokenUsageEntry> Entries,
    bool Succeeded,
    string? ErrorMessage = null)
{
    public IReadOnlyList<WeeklyQuotaSample> WeeklyQuotaSamples { get; init; } = Array.Empty<WeeklyQuotaSample>();

    public CodexParseCheckpoint? Checkpoint { get; init; }

    public bool Resumed { get; init; }

    public long BytesRead { get; init; }
}
