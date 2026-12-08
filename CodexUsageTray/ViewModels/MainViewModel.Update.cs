using System.Collections.ObjectModel;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Services;

namespace CodexUsageTray.ViewModels;

public sealed partial class MainViewModel
{
    private TokenUsageFilter _filter = new();

    public ObservableCollection<TokenBarItem> ProjectBars { get; } = [];
    public ObservableCollection<TokenBarItem> ModelBars { get; } = [];
    public ObservableCollection<TokenBarItem> RecentBars { get; } = [];
    public ObservableCollection<QuotaCycleItem> QuotaCycleRows { get; } = [];
    public ObservableCollection<string> BucketRows { get; } = [];

    public TokenUsageFilter Filter
    {
        get => _filter;
        set { _filter = value; OnPropertyChanged(nameof(FilterSummaryText)); }
    }

    public string FilterSummaryText => string.Join(" · ", new[]
    {
        Filter.From?.ToString("d", LanguageSettingsService.CurrentCulture),
        Filter.Through?.ToString("d", LanguageSettingsService.CurrentCulture),
        string.IsNullOrWhiteSpace(Filter.Workspace) ? null : Path.GetFileName(Filter.Workspace),
        Filter.Model,
        Filter.Mode is null ? null : AppText.Resource(Filter.Mode),
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    public string UsageSummaryText => IsRefreshing ? AppText.Refreshing :
        !_snapshot.HasLimits ? FailureText :
        AppText.FormatResource(_snapshot.IsStale(DateTimeOffset.Now) ? "StaleAt" : "UpdatedAt", _snapshot.CapturedAt.LocalDateTime);

    public string FiveHourResetText => ResetTextFor(_snapshot.FiveHourLimit);
    public string WeeklyResetText => ResetTextFor(_snapshot.WeeklyLimit);

    public string UsageDiagnosticsText => AppText.FormatResource("UsageDiagnostics",
        _snapshot.Source == "app-server" ? AppText.Resource("OfficialSource") : AppText.Resource("WebSource"),
        _snapshot.CapturedAt.LocalDateTime, FailureText);

    public string AccountTokensText => AppText.FormatResource("AccountTokens",
        _snapshot.AccountLifetimeTokens is long total ? AppText.FormatTokenCount(total) : AppText.UnavailableShort);

    public string ScanPerformanceText => AppText.FormatResource("ScanPerformance", _tokenSnapshot.ScanElapsedMilliseconds,
        _tokenSnapshot.ScanBytesRead / 1048576d, _tokenSnapshot.ScanWorkingSetBytes / 1048576d,
        _tokenSnapshot.CachedFileCount, _tokenSnapshot.IncrementalFileCount, _tokenSnapshot.FailedFileCount);

    public string TokenModeCoverageText => AppText.FormatResource("ModeCoverage", _tokenSnapshot.ModeCoveragePercent / 100,
        1 - _tokenSnapshot.ModeCoveragePercent / 100);

    public string RecentSummaryText => AppText.FormatResource("RecentSummary", TokenRecentFifteenMinuteText, TokenRecentHourText);

    private string FailureText => _snapshot.RefreshError is string error
        ? AppText.Resource(error is "NetworkError" or "ParseError" or "CliUnavailable" or "LoginRequired" or "Unsupported" ? error : "RefreshFailed")
        : _snapshot.HasLimits ? AppText.Resource("Ready") : AppText.Resource("Waiting");

    private string ResetTextFor(UsageLimitSnapshot? limit) =>
        UsageResetTimeFormatter.TryGetResetTime(limit, _snapshot.CapturedAt, out DateTimeOffset reset)
            ? AppText.FormatResource("ResetsIn", UsageResetTimeFormatter.FormatHoursUntilReset(limit! with { ResetsAt = reset }, DateTimeOffset.Now))
            : string.Empty;

    private void RefreshExtraProperties()
    {
        foreach (string property in new[] { nameof(UsageSummaryText), nameof(FiveHourResetText), nameof(WeeklyResetText),
            nameof(UsageDiagnosticsText), nameof(AccountTokensText), nameof(ScanPerformanceText), nameof(TokenModeCoverageText),
            nameof(RecentSummaryText), nameof(FilterSummaryText) })
        {
            OnPropertyChanged(property);
        }
        RefreshLimitBars();
        ReplaceRows(BucketRows, _snapshot.Buckets.SelectMany(bucket => bucket.Windows.Select(window =>
            AppText.FormatResource("BucketLine", bucket.Name, window.WindowMinutes, window.PercentRemaining,
                window.ResetsAt?.LocalDateTime.ToString("g", LanguageSettingsService.CurrentCulture) ?? "—"))));
    }

    private void RefreshExtraRows()
    {
        ReplaceRows(ProjectBars, TokenWorkspaceChartRows.Select(row => new TokenBarItem(row.Label, row.Value, row.Percent)));
        ReplaceRows(ModelBars, TokenModelChartRows.Select(row => new TokenBarItem(row.Label, row.Value, row.Percent)));
        ReplaceRows(RecentBars, TokenRecentHourChartRows.Select(row => new TokenBarItem(row.Label, row.Value, row.Percent)));
        ReplaceRows(QuotaCycleRows, _tokenSnapshot.WeeklyQuotaHistory.Cycles.Reverse().Select(cycle => new QuotaCycleItem(
            AppText.FormatResource("CycleReset", DateTimeOffset.FromUnixTimeSeconds(cycle.ResetsAt).LocalDateTime),
            (cycle.PeakUsedPercent / 100).ToString("P1", LanguageSettingsService.CurrentCulture),
            AppText.FormatResource("CycleObserved", cycle.FirstObservedAt.LocalDateTime, cycle.LastObservedAt.LocalDateTime))));
    }
}

public sealed record TokenBarItem(string Label, string Value, double Percent);
public sealed record QuotaCycleItem(string Reset, string Peak, string Observation);
