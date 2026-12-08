namespace CodexUsageTray.Core.Models;

/// <summary>One client's usage on one local calendar day.</summary>
public sealed record DailyClientUsage(DateOnly Day, string Client, long Tokens, decimal Cost, int Requests);
