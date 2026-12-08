namespace CodexUsageTray.Core.Models;

public sealed record TokenSessionSummary(
    string SessionId,
    string Workspace,
    TokenBreakdown Tokens,
    int MessageCount,
    DateTimeOffset LatestActivity)
{
    public long TotalTokens => Tokens.Total;
}
