using System.ComponentModel;
using System.Collections.ObjectModel;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Services;

namespace CodexUsageTray.ViewModels;

public sealed partial class MainViewModel : INotifyPropertyChanged
{
    private UsageSnapshot _snapshot = UsageSnapshot.Unknown(DateTimeOffset.Now, "Not refreshed yet");
    private TokenUsageSnapshot _tokenSnapshot = TokenUsageSnapshot.Empty(DateTimeOffset.Now, TokenMeterSettingsService.CurrentRange);
    private bool _isRefreshing;
    private bool _isTokenRefreshing;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string StatusText => AppText.StatusText(_snapshot.Status);

    public string RemainingText => ValueOrFallback(AppText.LocalizeKnownPageText(_snapshot.RemainingText), AppText.NoRemainingUsageDetected);

    public string FiveHourLimitText => FormatLimit(_snapshot.FiveHourLimit, AppText.NoFiveHourLimitDetected);

    public string WeeklyLimitText => FormatLimit(_snapshot.WeeklyLimit, AppText.NoWeeklyLimitDetected);

    public double FiveHourRemainingPercentValue => ClampPercent(_snapshot.FiveHourLimit?.PercentRemaining);

    public string FiveHourRemainingPercentText => _snapshot.FiveHourLimit is not null
        ? AppText.FormatCompactPercent((int)Math.Round(FiveHourRemainingPercentValue))
        : AppText.UnavailableShort;

    public double WeeklyRemainingPercentValue => ClampPercent(_snapshot.WeeklyLimit?.PercentRemaining);

    public string WeeklyRemainingPercentText => _snapshot.WeeklyLimit is null
        ? AppText.UnavailableShort
        : AppText.FormatCompactPercent((int)Math.Round(WeeklyRemainingPercentValue));

    public string UsedText => ValueOrFallback(_snapshot.UsedText, AppText.NoUsedUsageDetected);

    public string ResetText => ValueOrFallback(_snapshot.ResetText, AppText.NoResetTimeDetected);

    public string LastUpdatedText => _snapshot.CapturedAt.ToLocalTime().ToString("g", LanguageSettingsService.CurrentCulture);

    public string RefreshStateText => IsRefreshing ? AppText.Refreshing : AppText.Idle;

    public string TokenRefreshStateText => IsTokenRefreshing ? AppText.Refreshing : AppText.Idle;

    public string TokenStatusText => IsTokenRefreshing ? AppText.Refreshing : _tokenSnapshot.Status switch
    {
        "Token usage loaded" => AppText.TokenUsageLoaded,
        "No token usage detected" => AppText.NoTokenUsageDetected,
        _ when _tokenSnapshot.Status.StartsWith("Token usage unavailable", StringComparison.OrdinalIgnoreCase) => AppText.TokenUsageUnavailable,
        _ => _tokenSnapshot.Status,
    };

    public string TokenRangeText => AppText.TokenRangeText(TokenRange);

    public string TokenTotalText => AppText.FormatTokenCount(_tokenSnapshot.TotalTokens.Total);

    public string WeeklyQuotaTotalText => AppText.FormatWeeklyQuotaTotal(_tokenSnapshot.WeeklyQuotaHistory);

    public string WeeklyQuotaDetailText => AppText.FormatWeeklyQuotaDetail(_tokenSnapshot.WeeklyQuotaHistory);

    public string TokenFastModeText => AppText.FormatTokenCount(_tokenSnapshot.FastModeTokens.Total);

    public string TokenFastModeShareText => AppText.FormatFastModeShare(_tokenSnapshot);

    public string TokenModeBreakdownText => AppText.FormatModeBreakdown(_tokenSnapshot);

    public double TokenFastModePercent => _tokenSnapshot.FastModePercent;

    public string TokenFiveHourWindowText => _tokenSnapshot.HasFiveHourWindow
        ? AppText.FormatTokenCount(_tokenSnapshot.FiveHourWindowTokens.Total)
        : AppText.FiveHourWindowUnavailable;

    public string TokenFiveHourWindowRangeText => _tokenSnapshot.HasFiveHourWindow
        ? AppText.FormatTokenWindow(_tokenSnapshot.FiveHourWindowStart!.Value, _tokenSnapshot.FiveHourWindowEnd!.Value, _tokenSnapshot.FiveHourWindowMessageCount)
        : AppText.FiveHourWindowUnavailable;

    public string TokenWeeklyWindowText => _tokenSnapshot.HasWeeklyWindow
        ? AppText.FormatTokenCount(_tokenSnapshot.WeeklyWindowTokens.Total)
        : AppText.WeeklyWindowUnavailable;

    public string TokenWeeklyWindowRangeText => _tokenSnapshot.HasWeeklyWindow
        ? AppText.FormatTokenWindow(_tokenSnapshot.WeeklyWindowStart!.Value, _tokenSnapshot.WeeklyWindowEnd!.Value, _tokenSnapshot.WeeklyWindowMessageCount)
        : AppText.WeeklyWindowUnavailable;

    public string TokenRecentFifteenMinuteText => AppText.FormatTokenCount(_tokenSnapshot.RecentFifteenMinuteTokens.Total);

    public string TokenRecentFifteenMinuteRangeText => AppText.FormatTokenRecordCount(_tokenSnapshot.RecentFifteenMinuteMessageCount);

    public string TokenRecentHourText => AppText.FormatTokenCount(_tokenSnapshot.RecentHourTokens.Total);

    public string TokenRecentHourRangeText => AppText.FormatTokenRecordCount(_tokenSnapshot.RecentHourMessageCount);

    public string TokenCostText => AppText.FormatUsdCost(_tokenSnapshot.KnownCost);

    public string TokenBreakdownText => AppText.FormatTokenBreakdown(_tokenSnapshot.TotalTokens);

    public string TokenReliabilityText => AppText.FormatReliability(_snapshot, _tokenSnapshot);

    public string TokenFilesText => AppText.FormatTokenFiles(_tokenSnapshot.ScannedFileCount, _tokenSnapshot.FailedFileCount);

    public string TokenUnknownCostText => AppText.FormatUnknownCost(_tokenSnapshot.UnknownCostEntryCount);

    public bool HasTokenUnknownCost => _tokenSnapshot.UnknownCostEntryCount > 0;

    public string TokenPricingText => _tokenSnapshot.Pricing is null
        ? AppText.FormatUsdCost(null)
        : $"{_tokenSnapshot.Pricing.Status} - {AppText.Updated(_tokenSnapshot.Pricing.CapturedAt)}";

    public string TokenLastUpdatedText => _tokenSnapshot.CapturedAt.ToLocalTime().ToString("g", LanguageSettingsService.CurrentCulture);

    public TokenUsageRange TokenRange
    {
        get => _tokenSnapshot.Range;
        set
        {
            if (_tokenSnapshot.Range == value)
            {
                return;
            }

            TokenMeterSettingsService.SetRange(value);
            _tokenSnapshot = _tokenSnapshot with { Range = value };
            RefreshTokenLocalizedProperties();
            OnPropertyChanged(nameof(TokenSnapshot));
        }
    }

    public ObservableCollection<TokenChartBarRow> TokenRecentHourChartRows { get; } = [];

    public ObservableCollection<TokenChartBarRow> TokenWorkspaceChartRows { get; } = [];

    public ObservableCollection<TokenChartBarRow> TokenModelChartRows { get; } = [];

    public string WebViewDataFolder => AppPaths.WebViewUserDataFolder;

    public bool IsRefreshing
    {
        get => _isRefreshing;
        set
        {
            if (_isRefreshing == value)
            {
                return;
            }

            _isRefreshing = value;
            OnPropertyChanged(nameof(IsRefreshing));
            OnPropertyChanged(nameof(RefreshStateText));
            OnPropertyChanged(nameof(UsageSummaryText));
        }
    }

    public bool IsTokenRefreshing
    {
        get => _isTokenRefreshing;
        set
        {
            if (_isTokenRefreshing == value)
            {
                return;
            }

            _isTokenRefreshing = value;
            OnPropertyChanged(nameof(IsTokenRefreshing));
            OnPropertyChanged(nameof(TokenRefreshStateText));
            OnPropertyChanged(nameof(TokenStatusText));
        }
    }

    public UsageSnapshot Snapshot => _snapshot;

    public TokenUsageSnapshot TokenSnapshot => _tokenSnapshot;

    public void ApplySnapshot(UsageSnapshot snapshot)
    {
        _snapshot = snapshot;
        RefreshLocalizedProperties();
        OnPropertyChanged(nameof(Snapshot));
    }

    public void ApplyTokenSnapshot(TokenUsageSnapshot snapshot)
    {
        _tokenSnapshot = snapshot;
        RefreshChartRows();
        RefreshTokenLocalizedProperties();
        OnPropertyChanged(nameof(TokenSnapshot));
    }

    public void RefreshLocalization()
    {
        RefreshChartRows();
        RefreshLocalizedProperties();
    }

    private void RefreshLocalizedProperties()
    {
        RefreshExtraProperties();
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(RemainingText));
        OnPropertyChanged(nameof(FiveHourLimitText));
        OnPropertyChanged(nameof(WeeklyLimitText));
        OnPropertyChanged(nameof(FiveHourRemainingPercentValue));
        OnPropertyChanged(nameof(FiveHourRemainingPercentText));
        OnPropertyChanged(nameof(WeeklyRemainingPercentValue));
        OnPropertyChanged(nameof(WeeklyRemainingPercentText));
        OnPropertyChanged(nameof(UsedText));
        OnPropertyChanged(nameof(ResetText));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(RefreshStateText));
        RefreshTokenLocalizedProperties();
    }

    private void RefreshTokenLocalizedProperties()
    {
        RefreshExtraProperties();
        OnPropertyChanged(nameof(TokenRefreshStateText));
        OnPropertyChanged(nameof(TokenStatusText));
        OnPropertyChanged(nameof(TokenRangeText));
        OnPropertyChanged(nameof(TokenTotalText));
        OnPropertyChanged(nameof(WeeklyQuotaTotalText));
        OnPropertyChanged(nameof(WeeklyQuotaDetailText));
        OnPropertyChanged(nameof(TokenFastModeText));
        OnPropertyChanged(nameof(TokenFastModeShareText));
        OnPropertyChanged(nameof(TokenModeBreakdownText));
        OnPropertyChanged(nameof(TokenFastModePercent));
        OnPropertyChanged(nameof(TokenFiveHourWindowText));
        OnPropertyChanged(nameof(TokenFiveHourWindowRangeText));
        OnPropertyChanged(nameof(TokenWeeklyWindowText));
        OnPropertyChanged(nameof(TokenWeeklyWindowRangeText));
        OnPropertyChanged(nameof(TokenRecentFifteenMinuteText));
        OnPropertyChanged(nameof(TokenRecentFifteenMinuteRangeText));
        OnPropertyChanged(nameof(TokenRecentHourText));
        OnPropertyChanged(nameof(TokenRecentHourRangeText));
        OnPropertyChanged(nameof(TokenCostText));
        OnPropertyChanged(nameof(TokenBreakdownText));
        OnPropertyChanged(nameof(TokenReliabilityText));
        OnPropertyChanged(nameof(TokenFilesText));
        OnPropertyChanged(nameof(TokenUnknownCostText));
        OnPropertyChanged(nameof(HasTokenUnknownCost));
        OnPropertyChanged(nameof(TokenPricingText));
        OnPropertyChanged(nameof(TokenLastUpdatedText));

    }

    private void RefreshChartRows()
    {
        ReplaceRows(TokenRecentHourChartRows, BuildTimeBucketRows(_tokenSnapshot.RecentHourBuckets, useDateLabels: false));
        ReplaceRows(TokenWorkspaceChartRows, BuildWorkspaceChartRows(_tokenSnapshot.WorkspaceSummaries));
        ReplaceRows(TokenModelChartRows, BuildModelChartRows(_tokenSnapshot.ModelSummaries));
        RefreshExtraRows();
        RefreshPanel();
    }

    private static void ReplaceRows<T>(ObservableCollection<T> rows, IEnumerable<T> values)
    {
        rows.Clear();
        foreach (T value in values)
        {
            rows.Add(value);
        }
    }

    private static string FormatLimit(UsageLimitSnapshot? limit, string fallback)
    {
        if (limit is null)
        {
            return fallback;
        }

        string text = AppText.FormatRemainingPercent(limit.PercentRemaining);
        return string.IsNullOrWhiteSpace(limit.ResetText) ? text : $"{text} - {limit.ResetText}";
    }

    private static string ValueOrFallback(string value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static IEnumerable<TokenChartBarRow> BuildTimeBucketRows(IReadOnlyList<TokenTimeBucket> buckets, bool useDateLabels)
    {
        long maxTokens = buckets.Count == 0 ? 0 : buckets.Max(bucket => bucket.TotalTokens);
        return buckets.Select(bucket => new TokenChartBarRow(
            FormatBucketLabel(bucket, useDateLabels),
            AppText.FormatTokenCount(bucket.TotalTokens),
            AppText.FormatTokenRecordCount(bucket.MessageCount),
            PercentOfMax(bucket.TotalTokens, maxTokens)));
    }

    private static IEnumerable<TokenChartBarRow> BuildWorkspaceChartRows(IReadOnlyList<TokenWorkspaceSummary> summaries)
    {
        long maxTokens = summaries.Count == 0 ? 0 : summaries.Max(summary => summary.TotalTokens);
        return summaries.Select(summary => new TokenChartBarRow(
            summary.Workspace,
            AppText.FormatTokenCount(summary.TotalTokens),
            $"{AppText.FormatSessionCount(summary.SessionCount)} - {AppText.FormatLatestActivity(summary.LatestActivity)}",
            PercentOfMax(summary.TotalTokens, maxTokens)));
    }

    private static IEnumerable<TokenChartBarRow> BuildModelChartRows(IReadOnlyList<TokenModelSummary> summaries)
    {
        long maxTokens = summaries.Count == 0 ? 0 : summaries.Max(summary => summary.TotalTokens);
        return summaries.Select(summary => new TokenChartBarRow(
            summary.Model,
            AppText.FormatTokenCount(summary.TotalTokens),
            $"{summary.Client} / {ValueOrFallback(summary.Provider, "-")} - {AppText.FormatTokenRecordCount(summary.MessageCount)}",
            PercentOfMax(summary.TotalTokens, maxTokens)));
    }

    private static string FormatBucketLabel(TokenTimeBucket bucket, bool useDateLabels)
    {
        DateTimeOffset localStart = bucket.Start.ToLocalTime();
        return useDateLabels
            ? localStart.ToString("M/d", LanguageSettingsService.CurrentCulture)
            : localStart.ToString("HH:mm", LanguageSettingsService.CurrentCulture);
    }

    private static double ClampPercent(int? value)
    {
        return value is null ? 0 : Math.Clamp(value.Value, 0, 100);
    }

    private static double PercentOfMax(long value, long max)
    {
        return max <= 0 ? 0 : Math.Clamp((double)value / max * 100, 0, 100);
    }

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed record TokenChartBarRow(
        string Label,
        string Value,
        string Detail,
        double Percent);
}
