namespace CodexUsageTray.Core.Models;

public sealed record UsageBucket(string Id, string Name, IReadOnlyList<UsageLimitSnapshot> Windows);
