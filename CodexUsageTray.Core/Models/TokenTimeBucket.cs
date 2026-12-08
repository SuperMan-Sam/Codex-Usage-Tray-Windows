namespace CodexUsageTray.Core.Models;

public sealed record TokenTimeBucket(
    DateTimeOffset Start,
    DateTimeOffset End,
    TokenBreakdown Tokens,
    int MessageCount)
{
    public long TotalTokens => Tokens.Total;
}
