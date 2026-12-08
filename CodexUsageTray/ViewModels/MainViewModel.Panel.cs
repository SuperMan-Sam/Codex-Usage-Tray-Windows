using System.Collections.ObjectModel;
using System.Text;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.TokenMeter;
using CodexUsageTray.Services;

namespace CodexUsageTray.ViewModels;

// The usage panel: limit bars, a session, what is using the limits, a tip, and the daily chart.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan ClaudeShortWindow = TimeSpan.FromHours(5);
    private SessionUsageSummary? _session;
    private UsageInsightReport? _insights;
    private TimeSpan _insightWindow = TimeSpan.FromHours(24);
    private string? _insightClient;
    private string? _insightWorkspace;
    private string? _selectedSessionKey;
    private ClaudeLimitsSnapshot? _claudeLimits;
    private bool _claudeLimitsEnabled;
    private int _dailyDays = 7;
    private bool _dailyByCost = true;

    public ObservableCollection<LimitBarItem> LimitBars { get; } = [];
    public ObservableCollection<PanelStat> SessionStats { get; } = [];
    public ObservableCollection<PanelStat> SessionBreakdown { get; } = [];
    public ObservableCollection<InsightRow> InsightRows { get; } = [];
    public ObservableCollection<InsightGroupItem> InsightGroups { get; } = [];
    public ObservableCollection<SessionOption> SessionOptions { get; } = [];

    public TimeSpan InsightWindow
    {
        get => _insightWindow;
        set { if (_insightWindow != value) { _insightWindow = value; RefreshPanel(); } }
    }

    /// <summary>"codex", "claude", or null for both.</summary>
    public string? InsightClient
    {
        get => _insightClient;
        set
        {
            if (_insightClient != value)
            {
                _insightClient = value;
                _insightWorkspace = null;
                _selectedSessionKey = null;
                RefreshPanel();
            }
        }
    }

    public string? InsightWorkspace
    {
        get => _insightWorkspace;
        set { if (_insightWorkspace != value) { _insightWorkspace = value; RefreshPanel(); } }
    }

    /// <summary>"client\nsessionId", or null to follow the most recent session.</summary>
    public string? SelectedSessionKey
    {
        get => _selectedSessionKey;
        set { if (_selectedSessionKey != value) { _selectedSessionKey = value; RefreshPanel(); } }
    }

    public IReadOnlyList<string> InsightWorkspaceOptions => UsageInsightsCalculator.Workspaces(ClientEntries());

    public bool HasSession => _session is not null;
    public string SessionContextText => _session is null ? AppText.PanelNoSession
        : $"{AppText.ClientName(_session.Client)} · {UsageInsightsCalculator.DisplayWorkspace(_session.Workspace)}";
    public string SessionModelText => _session is null ? string.Empty
        : _session.Models.Count == 1 ? _session.Models[0].Label : AppText.PanelModelCount(_session.Models.Count);

    public bool HasInsights => _insights?.HasData == true;
    public bool HasNoInsights => !HasInsights;
    public string InsightNoteText => AppText.PanelInsightNote(_insightWindow, _insights?.CostWeighted == true);
    public bool HasInsightGroups => InsightGroups.Count > 0;
    public string InsightGroupsTitle => _insights?.GroupedByModel == true ? AppText.TokenModel : AppText.Resource("Project");

    public string TipText { get; private set; } = string.Empty;
    public bool HasTip => TipText.Length > 0;

    public ClaudeLimitsSnapshot? ClaudeLimits => _claudeLimits;

    /// <summary>Whether the official Claude limits opt-in is on; decides "off" versus "loading" before the first result.</summary>
    public bool ClaudeLimitsEnabled
    {
        get => _claudeLimitsEnabled;
        set { if (_claudeLimitsEnabled != value) { _claudeLimitsEnabled = value; RefreshLimitBars(); OnPropertyChanged(nameof(ClaudeLoginNeeded)); } }
    }

    /// <summary>The Claude Code CLI sign-in is missing or could not be renewed; the panel offers a sign-in button.</summary>
    public bool ClaudeLoginNeeded => _claudeLimitsEnabled && _claudeLimits?.Error is "NotSignedIn" or "LoginRequired" or "Expired";

    public int DailyDays
    {
        get => _dailyDays;
        set { if (_dailyDays != value) { _dailyDays = value; RefreshDaily(); } }
    }

    public bool DailyByCost
    {
        get => _dailyByCost;
        set { if (_dailyByCost != value) { _dailyByCost = value; RefreshDaily(); } }
    }

    public IReadOnlyList<DailyBar> DailyBars { get; private set; } = [];
    public string DailySummaryText { get; private set; } = string.Empty;

    /// <summary>Official Claude plan limits (opt-in), or null to show local estimates only.</summary>
    public void ApplyClaudeLimits(ClaudeLimitsSnapshot? limits)
    {
        _claudeLimits = limits;
        RefreshLimitBars();
        OnPropertyChanged(nameof(ClaudeLimits));
        OnPropertyChanged(nameof(ClaudeLoginNeeded));
    }

    /// <summary>The sessions behind one insight row, for its drill-down flyout.</summary>
    public IReadOnlyList<SessionOption> SessionsBehind(UsageInsightKind kind) =>
        UsageInsightsCalculator.TopSessions(_tokenSnapshot.RecentAgentEntries, DateTimeOffset.Now, _insightWindow, kind, _insightClient, _insightWorkspace)
            .Select(share => new SessionOption(share.Session.Key, $"{FormatShare(share.Share)}  {SessionLabel(share.Session)}"))
            .ToList();

    public string BuildCopyText()
    {
        StringBuilder text = new();
        text.AppendLine(AppText.PanelUsageTitle);
        foreach (LimitBarItem limit in LimitBars)
        {
            text.AppendLine($"{limit.Label}  {limit.Detail}  {limit.PercentText}".TrimEnd());
            if (limit.HasForecast)
            {
                text.AppendLine($"  {limit.Forecast}");
            }
        }

        if (_session is not null)
        {
            text.AppendLine().AppendLine($"{AppText.PanelSessionTitle} · {SessionContextText}");
            foreach (PanelStat stat in SessionStats.Concat(SessionBreakdown))
            {
                text.AppendLine($"{stat.Label}  {stat.Value}");
            }
        }

        if (HasInsights)
        {
            text.AppendLine().AppendLine(AppText.PanelInsightTitle);
            foreach (InsightRow row in InsightRows)
            {
                text.AppendLine($"{row.PercentText}  {row.Label}");
            }

            foreach (InsightGroupItem group in InsightGroups)
            {
                text.AppendLine($"{group.Label}  {group.Value}");
            }
        }

        return text.ToString().TrimEnd();
    }

    private IEnumerable<TokenUsageEntry> ClientEntries() => _tokenSnapshot.RecentAgentEntries
        .Where(entry => _insightClient is null || string.Equals(entry.Client, _insightClient, StringComparison.OrdinalIgnoreCase));

    private void RefreshLimitBars()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        List<LimitBarItem> rows = [];
        if (_snapshot.Buckets.Count > 0)
        {
            foreach (UsageBucket bucket in _snapshot.Buckets.OrderBy(bucket => bucket.Id == "codex" ? 0 : 1))
            {
                if (bucket.Id == "codex" && bucket.Windows.All(window => window.WindowMinutes != 300))
                {
                    rows.Add(MissingRow(AppText.PanelLimitLabel(300, null)));
                }

                foreach (UsageLimitSnapshot window in bucket.Windows.OrderBy(window => window.WindowMinutes))
                {
                    rows.Add(LimitRow(AppText.PanelLimitLabel(window.WindowMinutes, bucket.Id == "codex" ? null : bucket.Name), window, now));
                }
            }
        }
        else if (_snapshot.HasLimits)
        {
            rows.Add(_snapshot.FiveHourLimit is UsageLimitSnapshot fiveHour
                ? LimitRow(AppText.PanelLimitLabel(300, null), fiveHour, now)
                : MissingRow(AppText.PanelLimitLabel(300, null)));
            if (_snapshot.WeeklyLimit is UsageLimitSnapshot weekly) { rows.Add(LimitRow(AppText.PanelLimitLabel(10080, null), weekly, now)); }
        }
        else
        {
            // The overview always lists both clients, even before Codex has reported anything.
            rows.Add(MissingRow(AppText.PanelLimitLabel(300, null)));
        }

        List<TokenUsageEntry> claude = _tokenSnapshot.RecentAgentEntries
            .Where(entry => string.Equals(entry.Client, "claude", StringComparison.OrdinalIgnoreCase)).ToList();
        if (_claudeLimits is { Error: null } official)
        {
            foreach (ClaudeLimit limit in official.Limits)
            {
                rows.Add(LimitRow(AppText.PanelClaudeLimitLabel(limit.WindowMinutes, limit.Scope), ClaudeUsageLimitsReader.ToUsageLimit(limit), now));
            }
        }
        else
        {
            string status = _claudeLimits?.Error is string error ? AppText.PanelClaudeLimitError(error)
                : _claudeLimitsEnabled ? AppText.PanelClaudeLimitsLoading
                : AppText.PanelClaudeLimitsOff;
            rows.Add(new LimitBarItem(AppText.PanelClaudeOfficialLabel, status, string.Empty, 0, 0, false, string.Empty) { HasLogin = ClaudeLoginNeeded });

            // Without official numbers, show local spend over the matching windows instead of a bar.
            if (claude.Count > 0)
            {
                rows.Add(ClaudeRow(claude, ClaudeShortWindow, now));
            }
        }

        if (claude.Count > 0)
        {
            rows.Add(ClaudeRow(claude, UsageInsightsCalculator.MaximumWindow, now));
        }

        ReplaceRows(LimitBars, rows);
    }

    private void RefreshPanel()
    {
        IReadOnlyList<TokenUsageEntry> entries = _tokenSnapshot.RecentAgentEntries;
        IReadOnlyList<SessionReference> recent = UsageInsightsCalculator.RecentSessions(entries, _insightClient);
        if (_selectedSessionKey is not null && recent.All(session => session.Key != _selectedSessionKey)
            && UsageInsightsCalculator.Session(entries, _selectedSessionKey) is null)
        {
            _selectedSessionKey = null;
        }

        _session = _selectedSessionKey is null
            ? UsageInsightsCalculator.LatestSession(entries, _insightClient)
            : UsageInsightsCalculator.Session(entries, _selectedSessionKey);
        _insights = UsageInsightsCalculator.Analyze(entries, DateTimeOffset.Now, _insightWindow, _insightClient, _insightWorkspace);
        RefreshLimitBars();

        List<SessionOption> options = [new SessionOption(null, AppText.PanelLatestSession)];
        options.AddRange(recent.Select(session => new SessionOption(session.Key, SessionLabel(session))));
        if (_selectedSessionKey is not null && options.All(option => option.Key != _selectedSessionKey) && _session is not null)
        {
            options.Add(new SessionOption(_selectedSessionKey, SessionLabel(new SessionReference(_session.Client, _session.SessionId, _session.Workspace, _session.End))));
        }

        ReplaceRows(SessionOptions, options);
        ReplaceRows(SessionStats, _session is null ? [] : BuildSessionStats(_session));
        ReplaceRows(SessionBreakdown, _session is null ? [] : BuildBreakdown(_session.Tokens));
        // Hide rows that would round to 0%.
        ReplaceRows(InsightRows, _insights.Insights.Where(insight => insight.Share >= 0.005).Select(insight => new InsightRow(
            insight.Kind, FormatShare(insight.Share), AppText.PanelInsightLabel(insight.Kind), AppText.PanelInsightHint(insight.Kind))));
        ReplaceRows(InsightGroups, _insights.Groups.Select(group => new InsightGroupItem(
            group.Label, FormatShare(group.Share), group.Share * 100, _insights.GroupedByModel ? null : group.Key)));
        TipText = AppText.PanelTip(ChooseTip(_session, _insights));
        RefreshDaily();

        foreach (string property in new[] { nameof(HasSession), nameof(SessionContextText), nameof(SessionModelText), nameof(HasInsights),
            nameof(HasNoInsights), nameof(InsightNoteText), nameof(HasInsightGroups), nameof(InsightGroupsTitle), nameof(TipText), nameof(HasTip),
            nameof(InsightWorkspaceOptions), nameof(SelectedSessionKey) })
        {
            OnPropertyChanged(property);
        }
    }

    private void RefreshDaily()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        Dictionary<(DateOnly, string), DailyClientUsage> byDay = _tokenSnapshot.DailyUsage.ToDictionary(usage => (usage.Day, usage.Client));
        List<DailyBar> bars = [];
        decimal codexCost = 0, claudeCost = 0;
        long codexTokens = 0, claudeTokens = 0;
        for (int offset = _dailyDays - 1; offset >= 0; offset--)
        {
            DateOnly day = today.AddDays(-offset);
            byDay.TryGetValue((day, "codex"), out DailyClientUsage? codex);
            byDay.TryGetValue((day, "claude"), out DailyClientUsage? claude);
            codexCost += codex?.Cost ?? 0;
            claudeCost += claude?.Cost ?? 0;
            codexTokens += codex?.Tokens ?? 0;
            claudeTokens += claude?.Tokens ?? 0;
            double Value(DailyClientUsage? usage) => usage is null ? 0 : _dailyByCost ? (double)usage.Cost : usage.Tokens;
            string Text(DailyClientUsage? usage) => _dailyByCost ? AppText.FormatPanelUsd(usage?.Cost ?? 0) : AppText.FormatTokenCount(usage?.Tokens ?? 0);
            bars.Add(new DailyBar(day, Value(codex), Value(claude),
                AppText.PanelDailyTooltip(day, Text(codex), Text(claude), (codex?.Requests ?? 0) + (claude?.Requests ?? 0))));
        }

        DailyBars = bars;
        DailySummaryText = _dailyByCost
            ? AppText.PanelDailySummary(_dailyDays, AppText.FormatPanelUsd(codexCost), AppText.FormatPanelUsd(claudeCost))
            : AppText.PanelDailySummary(_dailyDays, AppText.FormatTokenCount(codexTokens), AppText.FormatTokenCount(claudeTokens));
        OnPropertyChanged(nameof(DailyBars));
        OnPropertyChanged(nameof(DailySummaryText));
    }

    internal static PanelTipKind ChooseTip(SessionUsageSummary? session, UsageInsightReport? insights)
    {
        double Share(UsageInsightKind kind) => insights?.Insights.FirstOrDefault(insight => insight.Kind == kind)?.Share ?? 0;
        if (Share(UsageInsightKind.LargeContext) >= 0.5 || session?.PeakContextTokens > UsageInsightsCalculator.LargeContextThreshold)
        {
            return session?.Client == "claude" ? PanelTipKind.ClaudeLongContext : PanelTipKind.CodexLongContext;
        }

        if (Share(UsageInsightKind.Subagent) >= 0.5) { return PanelTipKind.Subagents; }
        if (Share(UsageInsightKind.LongSession) >= 0.5) { return PanelTipKind.LongSessions; }
        if (Share(UsageInsightKind.FastMode) >= 0.3) { return PanelTipKind.FastMode; }
        if (session is { RequestCount: >= 5, CacheHitRate: < 0.5 }) { return PanelTipKind.LowCache; }
        return PanelTipKind.None;
    }

    private static string SessionLabel(SessionReference session) =>
        $"{AppText.ClientName(session.Client)} · {UsageInsightsCalculator.DisplayWorkspace(session.Workspace)} · {AppText.FormatPanelWhen(session.LatestActivity, DateTimeOffset.Now)}";

    private static IEnumerable<PanelStat> BuildSessionStats(SessionUsageSummary session)
    {
        yield return new(AppText.PanelCost, AppText.FormatPanelUsd(session.Cost));
        yield return new(AppText.PanelDuration, AppText.FormatPanelDuration(session.Duration));
        yield return new(AppText.PanelActive, AppText.FormatPanelDuration(session.ActiveTime));
        yield return new(AppText.PanelRequests, AppText.FormatCount(session.RequestCount));
        yield return new(AppText.TotalTokens, AppText.FormatTokenCount(session.Tokens.Total));
        yield return new(AppText.PanelCacheHit, FormatShare(session.CacheHitRate));
        yield return new(AppText.PanelPeakContext, AppText.FormatTokenCount(session.PeakContextTokens));
        if (session.Client == "codex") { yield return new("Fast", FormatShare(session.FastShare)); }
        foreach (UsageShare model in session.Models.Take(2))
        {
            yield return new(model.Label, FormatShare(model.Share));
        }
    }

    private static IEnumerable<PanelStat> BuildBreakdown(TokenBreakdown tokens)
    {
        yield return new(AppText.InputTokens, AppText.FormatTokenCount(tokens.Input));
        yield return new(AppText.OutputTokens, AppText.FormatTokenCount(tokens.Output));
        yield return new(AppText.CacheReadTokens, AppText.FormatTokenCount(tokens.CacheRead));
        if (tokens.CacheWrite > 0) { yield return new(AppText.CacheWriteTokens, AppText.FormatTokenCount(tokens.CacheWrite)); }
        if (tokens.Reasoning > 0) { yield return new(AppText.ReasoningTokens, AppText.FormatTokenCount(tokens.Reasoning)); }
    }

    private static LimitBarItem LimitRow(string label, UsageLimitSnapshot limit, DateTimeOffset now)
    {
        int used = Math.Clamp(100 - limit.PercentRemaining, 0, 100);
        bool hasReset = UsageResetTimeFormatter.TryGetResetTime(limit, now, out DateTimeOffset reset);
        string detail = hasReset ? AppText.FormatPanelReset(reset, now) : limit.ResetText;
        UsageForecast? forecast = hasReset && limit.WindowMinutes is int minutes ? UsageForecast.Project(used, reset, minutes, now) : null;
        return new LimitBarItem(label, detail, $"{used}%", used, used >= 90 ? 2 : used >= 75 ? 1 : 0, true,
            forecast is null ? string.Empty : AppText.FormatPanelForecast(forecast, now));
    }

    private static LimitBarItem MissingRow(string label) =>
        new(label, AppText.PanelLimitMissing, string.Empty, 0, 0, false, string.Empty);

    private static LimitBarItem ClaudeRow(List<TokenUsageEntry> claude, TimeSpan window, DateTimeOffset now)
    {
        List<TokenUsageEntry> inWindow = claude.Where(entry => entry.Timestamp > now - window).ToList();
        decimal? cost = inWindow.Count == 0 || inWindow.All(entry => entry.Cost is null) ? (inWindow.Count == 0 ? 0 : null) : inWindow.Sum(entry => entry.Cost ?? 0);
        return new LimitBarItem(AppText.PanelClaudeWindowLabel(window), AppText.FormatPanelRequests(inWindow.Count), AppText.FormatPanelUsd(cost), 0, 0, false, string.Empty);
    }

    private static string FormatShare(double share) =>
        Math.Round(share * 100).ToString("0", LanguageSettingsService.CurrentCulture) + "%";
}

public sealed record LimitBarItem(string Label, string Detail, string PercentText, double Percent, int Level, bool HasBar, string Forecast)
{
    public bool HasForecast => Forecast.Length > 0;

    /// <summary>Shows the "Sign in to Claude" button under this row.</summary>
    public bool HasLogin { get; init; }
}

public sealed record PanelStat(string Label, string Value);
public sealed record InsightRow(UsageInsightKind Kind, string PercentText, string Label, string Hint);

/// <param name="Workspace">Set for project groups, which can be clicked to scope the panel to that project.</param>
public sealed record InsightGroupItem(string Label, string Value, double Percent, string? Workspace);

public sealed record SessionOption(string? Key, string Label);

public sealed record DailyBar(DateOnly Day, double Codex, double Claude, string Tooltip);

public enum PanelTipKind
{
    None,
    CodexLongContext,
    ClaudeLongContext,
    Subagents,
    LongSessions,
    FastMode,
    LowCache,
}
