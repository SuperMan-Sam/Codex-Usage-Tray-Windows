using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

public enum UsageInsightKind
{
    LargeContext,
    LongSession,
    Subagent,
    FastMode,
}

public sealed record UsageInsight(UsageInsightKind Kind, double Share);

/// <param name="Key">Raw value behind <paramref name="Label"/> (e.g. the full workspace path) when it differs.</param>
public sealed record UsageShare(string Label, double Share, string? Key = null);

public sealed record SessionReference(string Client, string SessionId, string Workspace, DateTimeOffset LatestActivity)
{
    public string Key => $"{Client}\n{SessionId}";
}

public sealed record SessionShare(SessionReference Session, double Share);

public sealed record UsageInsightReport(
    TimeSpan Window,
    bool CostWeighted,
    int RequestCount,
    IReadOnlyList<UsageInsight> Insights,
    IReadOnlyList<UsageShare> Groups,
    bool GroupedByModel)
{
    public bool HasData => RequestCount > 0;
}

public sealed record SessionUsageSummary(
    string Client,
    string SessionId,
    string Workspace,
    DateTimeOffset Start,
    DateTimeOffset End,
    TimeSpan ActiveTime,
    int RequestCount,
    TokenBreakdown Tokens,
    decimal? Cost,
    double CacheHitRate,
    long PeakContextTokens,
    double FastShare,
    IReadOnlyList<UsageShare> Models)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Explains where recent Codex and Claude usage went: the latest session and the share of usage matching
/// expensive patterns. Each entry is one model request, so input + cache tokens is its context size.
/// </summary>
public static class UsageInsightsCalculator
{
    public const long LargeContextThreshold = 150_000;

    public static readonly TimeSpan MaximumWindow = TimeSpan.FromDays(7);

    public static readonly TimeSpan LongSessionThreshold = TimeSpan.FromHours(8);

    // Requests closer together than this count as continuous activity.
    public static readonly TimeSpan ActiveGap = TimeSpan.FromMinutes(5);

    private const int MaximumGroups = 5;

    public static IReadOnlyList<string> SupportedClients { get; } = ["codex", "claude"];

    public static bool IsSupportedClient(string client) => SupportedClients.Contains(client, StringComparer.OrdinalIgnoreCase);

    public static long ContextTokens(TokenUsageEntry entry) => entry.Tokens.Input + entry.Tokens.CacheRead + entry.Tokens.CacheWrite;

    public static SessionUsageSummary? LatestSession(IEnumerable<TokenUsageEntry> entries, string? client = null)
    {
        List<TokenUsageEntry> list = entries.Where(entry => entry.Tokens.HasAnyTokens && MatchesClient(entry, client)).ToList();
        if (list.Count == 0)
        {
            return null;
        }

        TokenUsageEntry latest = list.MaxBy(entry => entry.Timestamp)!;
        return Summarize(list
            .Where(entry => entry.SessionId == latest.SessionId && string.Equals(entry.Client, latest.Client, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Timestamp)
            .ToList());
    }

    public static UsageInsightReport Analyze(IEnumerable<TokenUsageEntry> entries, DateTimeOffset now, TimeSpan window, string? client = null, string? workspace = null)
    {
        List<TokenUsageEntry> recent = entries.Where(entry => entry.Tokens.HasAnyTokens && MatchesClient(entry, client)).ToList();

        // Session spans use the whole recent history so a session that started before the window still counts as long.
        HashSet<(string Client, string SessionId)> longSessions = LongSessions(recent);
        bool IsLongSession(TokenUsageEntry entry) => longSessions.Contains((entry.Client, entry.SessionId));

        List<TokenUsageEntry> scoped = recent
            .Where(entry => entry.Timestamp > now - window && entry.Timestamp <= now)
            .Where(entry => string.IsNullOrWhiteSpace(workspace) || string.Equals(WorkspaceOf(entry), workspace, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Estimated cost tracks limit consumption better than raw tokens (cache reads are cheap), so prefer it when complete.
        bool costWeighted = scoped.Count > 0 && scoped.All(entry => entry.Cost is not null);
        double Weight(TokenUsageEntry entry) => costWeighted ? (double)entry.Cost!.Value : entry.Tokens.Total;
        double total = scoped.Sum(Weight);
        double ShareOf(Func<TokenUsageEntry, bool> predicate) => total <= 0 ? 0 : scoped.Where(predicate).Sum(Weight) / total;

        List<UsageInsight> insights =
        [
            new(UsageInsightKind.LargeContext, ShareOf(entry => ContextTokens(entry) > LargeContextThreshold)),
            new(UsageInsightKind.Subagent, ShareOf(entry => !string.IsNullOrWhiteSpace(entry.Agent))),
            new(UsageInsightKind.LongSession, ShareOf(entry => IsLongSession(entry))),
            new(UsageInsightKind.FastMode, ShareOf(IsFast)),
        ];

        bool groupByModel = !string.IsNullOrWhiteSpace(workspace);
        List<UsageShare> groups = total <= 0
            ? []
            : scoped
                .GroupBy(entry => groupByModel ? entry.Model : WorkspaceOf(entry), StringComparer.OrdinalIgnoreCase)
                .Select(group => new UsageShare(groupByModel ? group.Key : DisplayWorkspace(group.Key), group.Sum(Weight) / total, group.Key))
                .OrderByDescending(share => share.Share)
                .Take(MaximumGroups)
                .ToList();

        return new UsageInsightReport(
            window,
            costWeighted,
            scoped.Count,
            insights.Where(insight => insight.Share > 0).OrderByDescending(insight => insight.Share).ToList(),
            groups,
            groupByModel);
    }

    /// <summary>Most recently active sessions first.</summary>
    public static IReadOnlyList<SessionReference> RecentSessions(IEnumerable<TokenUsageEntry> entries, string? client = null, int take = 10)
    {
        return entries
            .Where(entry => entry.Tokens.HasAnyTokens && MatchesClient(entry, client))
            .GroupBy(entry => (Client: entry.Client.ToLowerInvariant(), entry.SessionId))
            .Select(group =>
            {
                TokenUsageEntry latest = group.MaxBy(entry => entry.Timestamp)!;
                return new SessionReference(group.Key.Client, group.Key.SessionId, WorkspaceOf(latest), latest.Timestamp);
            })
            .OrderByDescending(session => session.LatestActivity)
            .Take(take)
            .ToList();
    }

    public static SessionUsageSummary? Session(IEnumerable<TokenUsageEntry> entries, string sessionKey)
    {
        List<TokenUsageEntry> session = entries
            .Where(entry => entry.Tokens.HasAnyTokens && $"{entry.Client.ToLowerInvariant()}\n{entry.SessionId}" == sessionKey)
            .OrderBy(entry => entry.Timestamp)
            .ToList();
        return session.Count == 0 ? null : Summarize(session);
    }

    /// <summary>The sessions contributing most to one insight, as a share of the whole window's usage.</summary>
    public static IReadOnlyList<SessionShare> TopSessions(IEnumerable<TokenUsageEntry> entries, DateTimeOffset now, TimeSpan window,
        UsageInsightKind kind, string? client = null, string? workspace = null, int take = 5)
    {
        List<TokenUsageEntry> recent = entries.Where(entry => entry.Tokens.HasAnyTokens && MatchesClient(entry, client)).ToList();
        HashSet<(string, string)> longSessions = LongSessions(recent);
        List<TokenUsageEntry> scoped = recent
            .Where(entry => entry.Timestamp > now - window && entry.Timestamp <= now)
            .Where(entry => string.IsNullOrWhiteSpace(workspace) || string.Equals(WorkspaceOf(entry), workspace, StringComparison.OrdinalIgnoreCase))
            .ToList();
        bool costWeighted = scoped.Count > 0 && scoped.All(entry => entry.Cost is not null);
        double Weight(TokenUsageEntry entry) => costWeighted ? (double)entry.Cost!.Value : entry.Tokens.Total;
        double total = scoped.Sum(Weight);
        if (total <= 0)
        {
            return [];
        }

        return scoped
            .Where(entry => Matches(kind, entry, longSessions))
            .GroupBy(entry => (Client: entry.Client.ToLowerInvariant(), entry.SessionId))
            .Select(group =>
            {
                TokenUsageEntry latest = group.MaxBy(entry => entry.Timestamp)!;
                return new SessionShare(new SessionReference(group.Key.Client, group.Key.SessionId, WorkspaceOf(latest), latest.Timestamp),
                    group.Sum(Weight) / total);
            })
            .OrderByDescending(share => share.Share)
            .Take(take)
            .ToList();
    }

    private static bool Matches(UsageInsightKind kind, TokenUsageEntry entry, HashSet<(string, string)> longSessions) => kind switch
    {
        UsageInsightKind.LargeContext => ContextTokens(entry) > LargeContextThreshold,
        UsageInsightKind.Subagent => !string.IsNullOrWhiteSpace(entry.Agent),
        UsageInsightKind.LongSession => longSessions.Contains((entry.Client, entry.SessionId)),
        UsageInsightKind.FastMode => IsFast(entry),
        _ => false,
    };

    private static HashSet<(string, string)> LongSessions(IEnumerable<TokenUsageEntry> entries) => entries
        .GroupBy(entry => (entry.Client, entry.SessionId))
        .Where(group => group.Max(entry => entry.Timestamp) - group.Min(entry => entry.Timestamp) >= LongSessionThreshold)
        .Select(group => group.Key)
        .ToHashSet();

    public static IReadOnlyList<string> Workspaces(IEnumerable<TokenUsageEntry> entries)
    {
        return entries.Select(WorkspaceOf)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string DisplayWorkspace(string workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
        {
            return "—";
        }

        string trimmed = workspace.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static SessionUsageSummary Summarize(List<TokenUsageEntry> session)
    {
        TokenBreakdown tokens = session.Aggregate(TokenBreakdown.Empty, (current, entry) => current.Add(entry.Tokens));
        TimeSpan active = TimeSpan.Zero;
        for (int index = 1; index < session.Count; index++)
        {
            TimeSpan gap = session[index].Timestamp - session[index - 1].Timestamp;
            if (gap > TimeSpan.Zero && gap <= ActiveGap)
            {
                active += gap;
            }
        }

        long context = tokens.Input + tokens.CacheRead + tokens.CacheWrite;
        long total = Math.Max(1, tokens.Total);
        List<UsageShare> models = session
            .GroupBy(entry => entry.Model, StringComparer.OrdinalIgnoreCase)
            .Select(group => new UsageShare(group.Key, (double)group.Sum(entry => entry.Tokens.Total) / total))
            .OrderByDescending(share => share.Share)
            .ToList();

        return new SessionUsageSummary(
            session[0].Client,
            session[0].SessionId,
            WorkspaceOf(session[^1]),
            session[0].Timestamp,
            session[^1].Timestamp,
            active,
            session.Count,
            tokens,
            session.All(entry => entry.Cost is null) ? null : session.Sum(entry => entry.Cost ?? 0),
            context == 0 ? 0 : (double)tokens.CacheRead / context,
            session.Max(ContextTokens),
            (double)session.Where(IsFast).Sum(entry => entry.Tokens.Total) / total,
            models);
    }

    private static bool MatchesClient(TokenUsageEntry entry, string? client) =>
        string.IsNullOrWhiteSpace(client)
            ? IsSupportedClient(entry.Client)
            : string.Equals(entry.Client, client, StringComparison.OrdinalIgnoreCase);

    private static bool IsFast(TokenUsageEntry entry) =>
        string.Equals(entry.RequestedServiceTier, "fast", StringComparison.OrdinalIgnoreCase)
        || string.Equals(entry.RequestedServiceTier, "priority", StringComparison.OrdinalIgnoreCase);

    private static string WorkspaceOf(TokenUsageEntry entry) => entry.WorkspaceKey ?? entry.WorkspaceLabel ?? string.Empty;
}
