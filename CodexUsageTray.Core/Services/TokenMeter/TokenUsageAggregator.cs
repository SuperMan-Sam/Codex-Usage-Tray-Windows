using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

public static class TokenUsageAggregator
{
    private static readonly string[] KnownServiceTiers = ["fast", "priority", "default"];
    private static readonly TimeSpan RecentHourBucketSize = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan WeeklyBucketSize = TimeSpan.FromDays(1);

    public const int DailyUsageDays = 30;

    public static TokenUsageSnapshot BuildSnapshot(
        IEnumerable<TokenUsageEntry> allEntries,
        TokenUsageRange range,
        DateTimeOffset capturedAt,
        PricingSnapshot? pricing,
        int scannedFileCount,
        int failedFileCount,
        TokenUsageWindow? fiveHourWindow = null,
        TokenUsageWindow? weeklyWindow = null,
        TokenUsageFilter? filter = null)
    {
        IReadOnlyList<TokenUsageEntry> list = allEntries as IReadOnlyList<TokenUsageEntry> ?? allEntries.ToList();
        return Complete(Prepare(list, range, capturedAt, filter), capturedAt, pricing, scannedFileCount, failedFileCount, fiveHourWindow, weeklyWindow);
    }

    /// <summary>
    /// The expensive, data-dependent half of a snapshot. It stays valid while the same entry list,
    /// range, filter and local day are used, so a refresh with unchanged logs only redoes <see cref="Complete"/>.
    /// </summary>
    public sealed class PreparedUsage
    {
        public required IReadOnlyList<TokenUsageEntry> Source { get; init; }
        public required TokenUsageRange Range { get; init; }
        public required TokenUsageFilter? Filter { get; init; }
        public required DateOnly Today { get; init; }
        public required List<TokenUsageEntry> Entries { get; init; }
        public required TokenBreakdown TotalTokens { get; init; }
        public required decimal KnownCost { get; init; }
        public required int UnknownCostCount { get; init; }
        public required int MessageCount { get; init; }
        public required List<TokenClientSummary> ClientSummaries { get; init; }
        public required List<TokenModelSummary> ModelSummaries { get; init; }
        public required string[] AvailableProjects { get; init; }
        public required string[] AvailableModels { get; init; }
        public required TokenBreakdown FastModeTokens { get; init; }
        public required TokenBreakdown StandardModeTokens { get; init; }
        public required TokenBreakdown UnknownModeTokens { get; init; }
        public required List<TokenWorkspaceSummary> WorkspaceSummaries { get; init; }
        public required List<TokenSessionSummary> SessionSummaries { get; init; }
        public required List<TokenUsageEntry> CodexEntries { get; init; }
        public required List<TokenUsageEntry> AgentEntries { get; init; }
        public required int ActiveCodexSessionEntryCount { get; init; }
        public required List<DailyClientUsage> DailyUsage { get; init; }

        public bool CanReuse(IReadOnlyList<TokenUsageEntry> source, TokenUsageRange range, DateTimeOffset capturedAt, TokenUsageFilter? filter) =>
            ReferenceEquals(source, Source) && range == Range && Equals(filter, Filter) && LocalDay(capturedAt) == Today;
    }

    public static PreparedUsage Prepare(IReadOnlyList<TokenUsageEntry> allEntryList, TokenUsageRange range, DateTimeOffset capturedAt, TokenUsageFilter? filter = null)
    {
        (DateTimeOffset Start, DateTimeOffset End)? bounds = RangeBounds(range, capturedAt);
        bool filtered = filter is not null && !filter.IsEmpty;
        List<TokenUsageEntry> entries = allEntryList
            .Where(entry => bounds is null || (entry.Timestamp >= bounds.Value.Start && entry.Timestamp < bounds.Value.End))
            .Where(entry => !filtered || filter!.Matches(entry))
            .Where(entry => entry.Tokens.HasAnyTokens || entry.Cost is not null)
            .ToList();

        List<TokenUsageEntry> codexEntries = [];
        List<TokenUsageEntry> agentEntries = [];
        foreach (TokenUsageEntry entry in allEntryList)
        {
            if (!entry.Tokens.HasAnyTokens)
            {
                continue;
            }

            if (IsCodexEntry(entry))
            {
                codexEntries.Add(entry);
            }

            if (UsageInsightsCalculator.IsSupportedClient(entry.Client))
            {
                agentEntries.Add(entry);
            }
        }

        List<TokenUsageEntry> rangedCodexEntries = entries
            .Where(IsCodexEntry)
            .Where(entry => entry.Tokens.HasAnyTokens)
            .ToList();

        List<TokenClientSummary> clientSummaries = entries
            .GroupBy(entry => entry.Client, StringComparer.OrdinalIgnoreCase)
            .Select(group => new TokenClientSummary(
                group.Key,
                TokenBreakdown.Sum(group),
                group.Sum(entry => Math.Max(1, entry.MessageCount)),
                SumNullableCost(group),
                group.Count(entry => entry.Tokens.HasAnyTokens && entry.Cost is null)))
            .OrderByDescending(summary => summary.TotalTokens)
            .ThenBy(summary => summary.Client, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<TokenModelSummary> modelSummaries = entries
            .GroupBy(entry => new ModelKey(entry.Client, entry.Provider, entry.Model))
            .Select(group => new TokenModelSummary(
                group.Key.Client,
                group.Key.Provider,
                group.Key.Model,
                TokenBreakdown.Sum(group),
                group.Sum(entry => Math.Max(1, entry.MessageCount)),
                SumNullableCost(group),
                group.Count(entry => entry.Tokens.HasAnyTokens && entry.Cost is null)))
            .OrderByDescending(summary => summary.TotalTokens)
            .ThenBy(summary => summary.Client, StringComparer.OrdinalIgnoreCase)
            .ThenBy(summary => summary.Model, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new PreparedUsage
        {
            Source = allEntryList,
            Range = range,
            Filter = filter,
            Today = LocalDay(capturedAt),
            Entries = entries,
            TotalTokens = TokenBreakdown.Sum(entries),
            KnownCost = entries.Where(entry => entry.Cost is not null).Sum(entry => entry.Cost!.Value),
            UnknownCostCount = entries.Count(entry => entry.Tokens.HasAnyTokens && entry.Cost is null),
            MessageCount = entries.Sum(entry => Math.Max(1, entry.MessageCount)),
            ClientSummaries = clientSummaries,
            ModelSummaries = modelSummaries,
            AvailableProjects = allEntryList.Select(entry => entry.WorkspaceKey ?? entry.WorkspaceLabel).Where(value => !string.IsNullOrWhiteSpace(value))
                .Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            AvailableModels = allEntryList.Select(entry => entry.Model).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            FastModeTokens = SumModeTokens(rangedCodexEntries, "fast", "priority"),
            StandardModeTokens = SumModeTokens(rangedCodexEntries, "default"),
            UnknownModeTokens = TokenBreakdown.Sum(rangedCodexEntries
                .Where(entry => !KnownServiceTiers.Contains(entry.RequestedServiceTier, StringComparer.OrdinalIgnoreCase))),
            WorkspaceSummaries = BuildWorkspaceSummaries(rangedCodexEntries),
            SessionSummaries = BuildSessionSummaries(rangedCodexEntries),
            CodexEntries = codexEntries,
            AgentEntries = agentEntries,
            ActiveCodexSessionEntryCount = CountActiveCodexSessionEntries(codexEntries.Where(entry => entry.Timestamp <= capturedAt).ToList()),
            DailyUsage = BuildDailyUsage(agentEntries, LocalDay(capturedAt)),
        };
    }

    /// <summary>The cheap, time-dependent half: quota windows and recent activity, recomputed every refresh.</summary>
    public static TokenUsageSnapshot Complete(
        PreparedUsage prepared,
        DateTimeOffset capturedAt,
        PricingSnapshot? pricing,
        int scannedFileCount,
        int failedFileCount,
        TokenUsageWindow? fiveHourWindow = null,
        TokenUsageWindow? weeklyWindow = null)
    {
        List<TokenUsageEntry> codexEntries = prepared.CodexEntries;
        WindowUsage fiveHourUsage = CountWindowUsage(codexEntries, fiveHourWindow, capturedAt);
        WindowUsage weeklyUsage = CountWindowUsage(codexEntries, weeklyWindow, capturedAt);
        WindowUsage recentFifteenMinuteUsage = CountWindowUsage(
            codexEntries,
            new TokenUsageWindow(capturedAt.AddMinutes(-15), capturedAt.AddTicks(1)),
            capturedAt);
        WindowUsage recentHourUsage = CountWindowUsage(
            codexEntries,
            new TokenUsageWindow(capturedAt.AddHours(-1), capturedAt.AddTicks(1)),
            capturedAt);
        IReadOnlyList<TokenTimeBucket> recentHourBuckets = BuildTimeBuckets(
            codexEntries,
            capturedAt.AddHours(-1),
            capturedAt,
            RecentHourBucketSize);
        IReadOnlyList<TokenTimeBucket> weeklyWindowBuckets = weeklyWindow is null
            ? Array.Empty<TokenTimeBucket>()
            : BuildTimeBuckets(codexEntries, weeklyWindow.Start, Min(weeklyWindow.End, capturedAt), WeeklyBucketSize);

        DateTimeOffset? latestCodexEntryAt = null;
        foreach (TokenUsageEntry entry in codexEntries)
        {
            if (entry.Timestamp <= capturedAt && (latestCodexEntryAt is null || entry.Timestamp > latestCodexEntryAt))
            {
                latestCodexEntryAt = entry.Timestamp;
            }
        }

        DateTimeOffset recentStart = capturedAt - UsageInsightsCalculator.MaximumWindow;
        List<TokenUsageEntry> recentAgentEntries = [];
        foreach (TokenUsageEntry entry in prepared.AgentEntries)
        {
            if (entry.Timestamp <= capturedAt && entry.Timestamp >= recentStart)
            {
                recentAgentEntries.Add(entry);
            }
        }

        List<TokenUsageEntry> entries = prepared.Entries;
        string status = entries.Count == 0 ? "No token usage detected" : "Token usage loaded";
        return new TokenUsageSnapshot(
            capturedAt,
            prepared.Range,
            prepared.TotalTokens,
            prepared.KnownCost == 0 && prepared.UnknownCostCount > 0 ? null : prepared.KnownCost,
            prepared.UnknownCostCount,
            prepared.MessageCount,
            scannedFileCount,
            failedFileCount,
            prepared.ClientSummaries,
            prepared.ModelSummaries,
            pricing,
            status)
        {
            Entries = entries,
            AvailableProjects = prepared.AvailableProjects,
            AvailableModels = prepared.AvailableModels,
            FastModeTokens = prepared.FastModeTokens,
            StandardModeTokens = prepared.StandardModeTokens,
            UnknownModeTokens = prepared.UnknownModeTokens,
            FiveHourWindowTokens = fiveHourUsage.Tokens,
            FiveHourWindowMessageCount = fiveHourUsage.MessageCount,
            FiveHourWindowStart = fiveHourWindow?.Start,
            FiveHourWindowEnd = fiveHourWindow?.End,
            WeeklyWindowTokens = weeklyUsage.Tokens,
            WeeklyWindowMessageCount = weeklyUsage.MessageCount,
            WeeklyWindowStart = weeklyWindow?.Start,
            WeeklyWindowEnd = weeklyWindow?.End,
            RecentFifteenMinuteTokens = recentFifteenMinuteUsage.Tokens,
            RecentFifteenMinuteMessageCount = recentFifteenMinuteUsage.MessageCount,
            RecentHourTokens = recentHourUsage.Tokens,
            RecentHourMessageCount = recentHourUsage.MessageCount,
            RecentHourBuckets = recentHourBuckets,
            WeeklyWindowBuckets = weeklyWindowBuckets,
            ActiveCodexSessionEntryCount = prepared.ActiveCodexSessionEntryCount,
            LatestCodexEntryAt = latestCodexEntryAt,
            WorkspaceSummaries = prepared.WorkspaceSummaries,
            SessionSummaries = prepared.SessionSummaries,
            RecentAgentEntries = recentAgentEntries,
            DailyUsage = prepared.DailyUsage,
        };
    }

    private static List<DailyClientUsage> BuildDailyUsage(List<TokenUsageEntry> agentEntries, DateOnly today)
    {
        DateOnly first = today.AddDays(-(DailyUsageDays - 1));
        DateTimeOffset start = LocalMidnight(first);
        DateTimeOffset end = LocalMidnight(today.AddDays(1));
        Dictionary<(DateOnly Day, string Client), (long Tokens, decimal Cost, int Requests)> totals = [];
        foreach (TokenUsageEntry entry in agentEntries)
        {
            if (entry.Timestamp < start || entry.Timestamp >= end)
            {
                continue;
            }

            var key = (DateOnly.FromDateTime(entry.Timestamp.LocalDateTime), entry.Client.ToLowerInvariant());
            totals.TryGetValue(key, out var value);
            totals[key] = (value.Tokens + entry.Tokens.Total, value.Cost + (entry.Cost ?? 0), value.Requests + 1);
        }

        return totals
            .Select(pair => new DailyClientUsage(pair.Key.Day, pair.Key.Client, pair.Value.Tokens, pair.Value.Cost, pair.Value.Requests))
            .OrderBy(usage => usage.Day)
            .ThenBy(usage => usage.Client, StringComparer.Ordinal)
            .ToList();
    }

    private static DateOnly LocalDay(DateTimeOffset value) => DateOnly.FromDateTime(value.ToLocalTime().DateTime);

    private static TokenBreakdown SumModeTokens(IEnumerable<TokenUsageEntry> entries, params string[] tiers)
    {
        return TokenBreakdown.Sum(entries.Where(entry => tiers.Contains(entry.RequestedServiceTier, StringComparer.OrdinalIgnoreCase)));
    }

    // Local calendar days as instants, so entries are compared without a per-entry time zone conversion.
    private static (DateTimeOffset Start, DateTimeOffset End)? RangeBounds(TokenUsageRange range, DateTimeOffset now)
    {
        DateOnly today = DateOnly.FromDateTime(now.ToLocalTime().DateTime);
        (DateOnly First, DateOnly AfterLast)? days = range switch
        {
            TokenUsageRange.Today => (today, today.AddDays(1)),
            TokenUsageRange.Last7Days => (today.AddDays(-6), today.AddDays(1)),
            TokenUsageRange.CurrentMonth => (new DateOnly(today.Year, today.Month, 1), new DateOnly(today.Year, today.Month, 1).AddMonths(1)),
            _ => null,
        };
        return days is null ? null : (LocalMidnight(days.Value.First), LocalMidnight(days.Value.AfterLast));
    }

    internal static DateTimeOffset LocalMidnight(DateOnly day)
    {
        DateTime local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    private static decimal? SumNullableCost(IEnumerable<TokenUsageEntry> entries)
    {
        decimal total = 0;
        bool any = false;
        foreach (TokenUsageEntry entry in entries)
        {
            if (entry.Cost is not null)
            {
                any = true;
                total += entry.Cost.Value;
            }
        }

        return any ? total : null;
    }

    private static WindowUsage CountWindowUsage(
        IEnumerable<TokenUsageEntry> entries,
        TokenUsageWindow? window,
        DateTimeOffset capturedAt)
    {
        if (window is null)
        {
            return new WindowUsage(TokenBreakdown.Empty, 0);
        }

        long input = 0, output = 0, cacheRead = 0, cacheWrite = 0, reasoning = 0;
        int messages = 0;
        foreach (TokenUsageEntry entry in entries)
        {
            if (entry.Timestamp < window.Start || entry.Timestamp >= window.End || entry.Timestamp > capturedAt
                || !entry.Tokens.HasAnyTokens || !IsCodexEntry(entry))
            {
                continue;
            }

            input += entry.Tokens.Input;
            output += entry.Tokens.Output;
            cacheRead += entry.Tokens.CacheRead;
            cacheWrite += entry.Tokens.CacheWrite;
            reasoning += entry.Tokens.Reasoning;
            messages += Math.Max(1, entry.MessageCount);
        }

        return new WindowUsage(new TokenBreakdown(input, output, cacheRead, cacheWrite, reasoning), messages);
    }

    private static IReadOnlyList<TokenTimeBucket> BuildTimeBuckets(
        IEnumerable<TokenUsageEntry> entries,
        DateTimeOffset start,
        DateTimeOffset end,
        TimeSpan bucketSize)
    {
        if (end <= start || bucketSize <= TimeSpan.Zero)
        {
            return Array.Empty<TokenTimeBucket>();
        }

        List<TokenUsageEntry> entryList = [];
        foreach (TokenUsageEntry entry in entries)
        {
            if (entry.Timestamp >= start && entry.Timestamp < end && entry.Tokens.HasAnyTokens && IsCodexEntry(entry))
            {
                entryList.Add(entry);
            }
        }

        List<TokenTimeBucket> buckets = [];
        DateTimeOffset bucketStart = start;
        while (bucketStart < end)
        {
            DateTimeOffset bucketEnd = Min(bucketStart.Add(bucketSize), end);
            List<TokenUsageEntry> bucketEntries = entryList
                .Where(entry => entry.Timestamp >= bucketStart && entry.Timestamp < bucketEnd)
                .ToList();

            buckets.Add(new TokenTimeBucket(
                bucketStart,
                bucketEnd,
                TokenBreakdown.Sum(bucketEntries),
                bucketEntries.Sum(entry => Math.Max(1, entry.MessageCount))));
            bucketStart = bucketEnd;
        }

        return buckets;
    }

    private static List<TokenWorkspaceSummary> BuildWorkspaceSummaries(IEnumerable<TokenUsageEntry> entries)
    {
        return entries
            .GroupBy(entry => NormalizeSummaryText(entry.WorkspaceLabel ?? entry.WorkspaceKey, "Unknown workspace"), StringComparer.OrdinalIgnoreCase)
            .Select(group => new TokenWorkspaceSummary(
                group.Key,
                TokenBreakdown.Sum(group),
                group.Sum(entry => Math.Max(1, entry.MessageCount)),
                group.Select(entry => entry.SessionId).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                group.Max(entry => entry.Timestamp)))
            .OrderByDescending(summary => summary.TotalTokens)
            .ThenByDescending(summary => summary.LatestActivity)
            .ThenBy(summary => summary.Workspace, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<TokenSessionSummary> BuildSessionSummaries(IEnumerable<TokenUsageEntry> entries)
    {
        return entries
            .GroupBy(entry => NormalizeSummaryText(entry.SessionId, "Unknown session"), StringComparer.OrdinalIgnoreCase)
            .Select(group => new TokenSessionSummary(
                group.Key,
                NormalizeSummaryText(group.OrderByDescending(entry => entry.Timestamp).FirstOrDefault()?.WorkspaceLabel, "Unknown workspace"),
                TokenBreakdown.Sum(group),
                group.Sum(entry => Math.Max(1, entry.MessageCount)),
                group.Max(entry => entry.Timestamp)))
            .OrderByDescending(summary => summary.TotalTokens)
            .ThenByDescending(summary => summary.LatestActivity)
            .ThenBy(summary => summary.SessionId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsCodexEntry(TokenUsageEntry entry)
    {
        return string.Equals(entry.Client, "codex", StringComparison.OrdinalIgnoreCase);
    }

    // Thousands of entries share each source file, so classify every path once.
    private static int CountActiveCodexSessionEntries(List<TokenUsageEntry> codexEntries)
    {
        Dictionary<string, bool> activeByPath = new(StringComparer.Ordinal);
        int count = 0;
        foreach (TokenUsageEntry entry in codexEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.SourcePath))
            {
                continue;
            }

            if (!activeByPath.TryGetValue(entry.SourcePath, out bool active))
            {
                active = IsActiveCodexSessionSource(entry);
                activeByPath[entry.SourcePath] = active;
            }

            count += active ? 1 : 0;
        }

        return count;
    }

    private static bool IsActiveCodexSessionSource(TokenUsageEntry entry)
    {
        if (!IsCodexEntry(entry) || string.IsNullOrWhiteSpace(entry.SourcePath))
        {
            return false;
        }

        string normalizedPath = entry.SourcePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        return normalizedPath.Contains($"{Path.DirectorySeparatorChar}sessions{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            && !normalizedPath.Contains($"{Path.DirectorySeparatorChar}archived_sessions{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSummaryText(string? value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static DateTimeOffset Min(DateTimeOffset first, DateTimeOffset second)
    {
        return first <= second ? first : second;
    }

    private sealed record ModelKey(string Client, string Provider, string Model);

    private sealed record WindowUsage(TokenBreakdown Tokens, int MessageCount);
}
