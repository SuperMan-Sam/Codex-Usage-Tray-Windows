using CodexUsageTray.Controls;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CodexUsageTray;

public sealed partial class MainPage
{
    private static readonly HttpClient ClaudeHttpClient = new();
    private readonly ClaudeUsageLimitsReader _claudeLimitsReader = new(ClaudeHttpClient);

    /// <summary>Raised with the latest official Claude limits, or null when the opt-in is off.</summary>
    public event EventHandler<ClaudeLimitsSnapshot?>? ClaudeLimitsChanged;

    private void ApplyPanelLocalization()
    {
        PanelRangeTitle.Text = $"{AppText.PanelRangeTitle} · {AppText.TokenRangeText(ViewModel.TokenRange)}";
        DailyTitle.Text = AppText.PanelDailyTitle;
        DailyMetricCost.Content = AppText.PanelDailyCost;
        DailyMetricTokens.Content = AppText.PanelDailyTokens;
        DailyDays7.Content = AppText.PanelDays(7);
        DailyDays30.Content = AppText.PanelDays(30);
        AutomationProperties.SetName(DailyMetricComboBox, AppText.PanelDailyTitle);
        AutomationProperties.SetName(DailyDaysComboBox, AppText.TokenRange);
        ClaudeLegendSwatch.Fill = DailyUsageChart.ClaudeColor;
        TokenDetailsTab.Header = AppText.PanelDetailsTab;
        DetailsProjectsTitle.Text = AppText.TokenWorkspaces;
        DetailsModelsTitle.Text = AppText.TokenModels;
        DetailsCyclesTitle.Text = AppText.Resource("History");
    }

    private void OnDailyMetricChanged(object sender, SelectionChangedEventArgs args)
    {
        if (DailyMetricComboBox.SelectedItem is ComboBoxItem { Tag: string metric })
        {
            ViewModel.DailyByCost = metric == "cost";
        }
    }

    private void OnDailyDaysChanged(object sender, SelectionChangedEventArgs args)
    {
        if (DailyDaysComboBox.SelectedItem is ComboBoxItem { Tag: string days } && int.TryParse(days, out int value))
        {
            ViewModel.DailyDays = value;
        }
    }

    private void OnClaudeLoginCompleted(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!_isShuttingDown)
            {
                await RefreshClaudeLimitsAsync();
            }
        });

    /// <summary>Fetches official Claude limits when the user opted in; clears them otherwise.</summary>
    internal async Task RefreshClaudeLimitsAsync()
    {
        ViewModel.ClaudeLimitsEnabled = ClaudeLimitsSettingsService.Enabled;
        ClaudeLimitsSnapshot? limits = ClaudeLimitsSettingsService.Enabled
            ? await _claudeLimitsReader.ReadAsync(cancellationToken: _shutdownCancellation.Token)
            : null;
        if (limits?.Error == "Expired" && ClaudeLimitsSettingsService.Enabled
            && await ClaudeTokenRefresher.TryRefreshAsync(_shutdownCancellation.Token))
        {
            limits = await _claudeLimitsReader.ReadAsync(cancellationToken: _shutdownCancellation.Token);
        }

        if (_isShuttingDown)
        {
            return;
        }

        ViewModel.ApplyClaudeLimits(limits);
        ClaudeLimitsChanged?.Invoke(this, limits);
    }
}
