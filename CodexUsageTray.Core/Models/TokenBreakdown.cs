namespace CodexUsageTray.Core.Models;

public sealed record TokenBreakdown(
    long Input,
    long Output,
    long CacheRead,
    long CacheWrite,
    long Reasoning)
{
    public static TokenBreakdown Empty { get; } = new(0, 0, 0, 0, 0);

    public long Total => Input + Output + CacheRead + CacheWrite + Reasoning;

    public bool HasAnyTokens => Total > 0;

    /// <summary>Sums entry tokens without allocating an intermediate record per entry.</summary>
    public static TokenBreakdown Sum(IEnumerable<TokenUsageEntry> entries)
    {
        long input = 0, output = 0, cacheRead = 0, cacheWrite = 0, reasoning = 0;
        foreach (TokenUsageEntry entry in entries)
        {
            TokenBreakdown tokens = entry.Tokens;
            input += tokens.Input;
            output += tokens.Output;
            cacheRead += tokens.CacheRead;
            cacheWrite += tokens.CacheWrite;
            reasoning += tokens.Reasoning;
        }

        return new TokenBreakdown(input, output, cacheRead, cacheWrite, reasoning);
    }

    public TokenBreakdown Add(TokenBreakdown other)
    {
        return new TokenBreakdown(
            Input + other.Input,
            Output + other.Output,
            CacheRead + other.CacheRead,
            CacheWrite + other.CacheWrite,
            Reasoning + other.Reasoning);
    }
}
