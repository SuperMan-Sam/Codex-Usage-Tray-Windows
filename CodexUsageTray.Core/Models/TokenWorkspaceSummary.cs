namespace CodexUsageTray.Core.Models;

public sealed record TokenWorkspaceSummary(
    string Workspace,
    TokenBreakdown Tokens,
    int MessageCount,
    int SessionCount,
    DateTimeOffset LatestActivity)
{
    public long TotalTokens => Tokens.Total;
}
