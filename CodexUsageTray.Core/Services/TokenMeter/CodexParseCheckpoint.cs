namespace CodexUsageTray.Core.Services.TokenMeter;

public sealed record CodexParseCheckpoint(long Offset, DateTime CreationTimeUtc, string PrefixHash, string TailHash, CodexParserState State);

public sealed record CodexParserState(string SessionId, string Model, string Provider, string? Workspace,
    TokenUsageFileParser.CodexTotals? PreviousTotals, string? ThreadId, string? TurnId, string? RequestedServiceTier);
