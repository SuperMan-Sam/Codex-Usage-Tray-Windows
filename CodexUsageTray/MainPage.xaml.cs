using System.Text.Json;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.TokenMeter;
using CodexUsageTray.Services;
using CodexUsageTray.ViewModels;
using CodexUsageTray.Widgets;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace CodexUsageTray;

public sealed partial class MainPage : Page
{
    private static readonly TimeSpan UsageRenderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan UsageRenderPollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan UsageRefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TokenRefreshInterval = TimeSpan.FromMinutes(1);

    private readonly UsagePageParser _parser = new();
    private readonly TokenUsageMeter _tokenUsageMeter = new();
    private readonly CodexAppServerReader _structuredUsage = new();
    private readonly DispatcherQueueTimer _usageRefreshTimer;
    private readonly DispatcherQueueTimer _tokenRefreshTimer;
    private TrayIconService? _trayIcon;
    private bool _isUsageRefreshInProgress;
    private bool _isTokenRefreshInProgress;
    private bool _tokenRefreshPending;
    private UsageSnapshot? _pendingTokenUsageSnapshot;
    private readonly CancellationTokenSource _shutdownCancellation = new();
    private bool _isShuttingDown;
    private bool _isWebViewReady;
    private (TokenUsageWindow? FiveHour, TokenUsageWindow? Weekly) _lastTokenWindows;

    public MainPage()
    {
        InitializeComponent();
        ViewModel.ClaudeLimitsEnabled = ClaudeLimitsSettingsService.Enabled;
        OverviewPanel.ViewModel = ViewModel;

        _usageRefreshTimer = DispatcherQueue.CreateTimer();
        _usageRefreshTimer.Interval = UsageRefreshInterval;
        _usageRefreshTimer.Tick += OnUsageRefreshTimerTick;

        _tokenRefreshTimer = DispatcherQueue.CreateTimer();
        _tokenRefreshTimer.Interval = TokenRefreshInterval;
        _tokenRefreshTimer.Tick += OnTokenRefreshTimerTick;

        Loaded += OnLoaded;
        LanguageSettingsService.LanguageChanged += OnLanguageChanged;
        ClaudeLoginService.Completed += OnClaudeLoginCompleted;
        ApplyLocalization();
        ViewModel.ApplySnapshot(UsageSnapshotCache.LoadOrUnknown());
    }

    public MainViewModel ViewModel { get; } = new();

    public event EventHandler<UsageSnapshot>? SnapshotChanged;

    public event EventHandler<TokenUsageSnapshot>? TokenSnapshotChanged;

    internal void AttachTrayIcon(TrayIconService trayIcon)
    {
        _trayIcon = trayIcon;
        _trayIcon.Update(ViewModel.Snapshot);
        _trayIcon.Update(ViewModel.TokenSnapshot);
    }

    public async Task RefreshAsync()
    {
        await RefreshUsageAndTokenAsync(forceTokenRefresh: true);
    }

    // Token stats depend on the quota only through its reset windows; when those are unchanged the
    // minute timer keeps tokens fresh, so automatic quota refreshes skip a second full token pass.
    private async Task RefreshUsageAndTokenAsync(bool forceTokenRefresh = false)
    {
        if (_isShuttingDown || _isUsageRefreshInProgress)
        {
            return;
        }

        _isUsageRefreshInProgress = true;
        ViewModel.IsRefreshing = true;

        try
        {
            UsageSnapshot usageSnapshot = await _structuredUsage.ReadAsync(_shutdownCancellation.Token);
            if (!usageSnapshot.HasLimits)
            {
                try
                {
                    await EnsureWebViewAsync();
                    if (await NavigateToUsagePageAsync())
                    {
                        UsageSnapshot webSnapshot = await CaptureUsageSnapshotAsync();
                        if (webSnapshot.HasLimits) { usageSnapshot = webSnapshot; }
                        else if (webSnapshot.Status is UsageStatus.LoginRequired or UsageStatus.Unsupported)
                        {
                            usageSnapshot = webSnapshot with { RefreshError = webSnapshot.Status.ToString(), AccountKey = usageSnapshot.AccountKey };
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    System.Diagnostics.Trace.TraceWarning("Web quota fallback failed: {0}", ex.GetType().Name);
                }
            }
            ApplySnapshot(usageSnapshot);
            await RefreshClaudeLimitsAsync();
            if (forceTokenRefresh || !Equals(TokenWindowsFor(ViewModel.Snapshot), _lastTokenWindows))
            {
                await RefreshTokenUsageAsync(ViewModel.Snapshot);
            }
        }
        catch (OperationCanceledException) when (_isShuttingDown) { }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Quota refresh failed: {0}", ex.GetType().Name);
            ApplySnapshot(UsageSnapshot.Unknown(DateTimeOffset.Now) with { RefreshError = "NetworkError" });
        }
        finally
        {
            ViewModel.IsRefreshing = false;
            _isUsageRefreshInProgress = false;
        }
    }

    private async Task RefreshTokenUsageAsync(UsageSnapshot? usageSnapshot = null)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _pendingTokenUsageSnapshot = usageSnapshot ?? ViewModel.Snapshot;
        _tokenRefreshPending = true;
        if (_isTokenRefreshInProgress)
        {
            return;
        }

        _isTokenRefreshInProgress = true;
        ViewModel.IsTokenRefreshing = true;
        try
        {
            do
            {
                _tokenRefreshPending = false;
                TokenUsageSnapshot snapshot = await RefreshTokenUsageCoreAsync(_pendingTokenUsageSnapshot);
                if (!_isShuttingDown && !_tokenRefreshPending && snapshot.Range == ViewModel.TokenRange)
                {
                    ApplyTokenSnapshot(snapshot);
                }
            }
            while (!_isShuttingDown && _tokenRefreshPending);
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
            // The app is exiting; no result should be delivered to its closed window.
        }
        finally
        {
            ViewModel.IsTokenRefreshing = false;
            _isTokenRefreshInProgress = false;
        }
    }

    public async Task OpenUsagePageAsync()
    {
        UsagePageTab.Visibility = Visibility.Visible;
        ContentTabs.SelectedItem = UsagePageTab;
        ResizeUsageWebViewToHost();
        await EnsureWebViewAsync();
        UsageWebView.CoreWebView2.Navigate(AppText.UsageUrl);
    }

    public async Task ShowSettingsDialogAsync()
    {
        CheckBox startupCheckBox = new()
        {
            Content = AppText.StartWithWindows,
            IsChecked = StartupService.IsEnabled(),
        };
        startupCheckBox.Checked += (_, _) => StartupService.SetEnabled(true);
        startupCheckBox.Unchecked += (_, _) => StartupService.SetEnabled(false);
        AutomationProperties.SetName(startupCheckBox, AppText.StartWithWindows);
        AutomationProperties.SetAutomationId(startupCheckBox, "StartupSetting");

        List<LanguageOption> languageOptions = CreateLanguageOptions();
        ComboBox languageComboBox = new()
        {
            ItemsSource = languageOptions,
            DisplayMemberPath = nameof(LanguageOption.DisplayName),
            SelectedItem = languageOptions.First(option => option.Mode == LanguageSettingsService.CurrentMode),
            MinWidth = 220,
        };
        languageComboBox.SelectionChanged += (_, _) =>
        {
            if (languageComboBox.SelectedItem is LanguageOption option)
            {
                LanguageSettingsService.SetMode(option.Mode);
            }
        };
        AutomationProperties.SetName(languageComboBox, AppText.Language);
        AutomationProperties.SetAutomationId(languageComboBox, "LanguageSetting");

        StackPanel languagePanel = new()
        {
            Spacing = 4,
        };
        languagePanel.Children.Add(new TextBlock { Text = AppText.Language });
        languagePanel.Children.Add(languageComboBox);

        TextBlock fontSizeValueText = new()
        {
            Text = AppText.FontSizeValue(LanguageSettingsService.TaskbarFontSize),
        };
        Slider fontSizeSlider = new()
        {
            Minimum = LanguageSettingsService.MinimumTaskbarFontSize,
            Maximum = LanguageSettingsService.MaximumTaskbarFontSize,
            StepFrequency = 0.5,
            Value = LanguageSettingsService.TaskbarFontSize,
            SmallChange = 0.5,
            LargeChange = 1.0,
            MaxWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(fontSizeSlider, AppText.TaskbarFontSize);
        AutomationProperties.SetAutomationId(fontSizeSlider, "TaskbarFontSizeSetting");
        fontSizeSlider.ValueChanged += (_, args) =>
        {
            double fontSize = Math.Round(args.NewValue * 2, MidpointRounding.AwayFromZero) / 2;
            fontSizeValueText.Text = AppText.FontSizeValue(fontSize);
            LanguageSettingsService.SetTaskbarFontSize(fontSize);
        };

        StackPanel fontSizePanel = new()
        {
            Spacing = 4,
        };
        fontSizePanel.Children.Add(new TextBlock { Text = AppText.TaskbarFontSize });
        fontSizePanel.Children.Add(fontSizeSlider);
        fontSizePanel.Children.Add(fontSizeValueText);

        StackPanel content = new()
        {
            Spacing = 8,
        };
        content.Children.Add(languagePanel);
        content.Children.Add(fontSizePanel);
        content.Children.Add(startupCheckBox);
        ToggleSwitch alerts = new() { Header = AppText.Resource("Notifications"), IsOn = NotificationSettingsService.Enabled };
        AutomationProperties.SetName(alerts, AppText.Resource("Notifications"));
        AutomationProperties.SetAutomationId(alerts, "QuotaAlertsSetting");
        ToolTipService.SetToolTip(alerts, AppText.Resource("NotificationsDetail"));
        alerts.Toggled += (_, _) => NotificationSettingsService.SetEnabled(alerts.IsOn);
        content.Children.Add(alerts);
        ToggleSwitch claudeLimits = new() { Header = AppText.ClaudeLimitsSetting, IsOn = ClaudeLimitsSettingsService.Enabled };
        AutomationProperties.SetName(claudeLimits, AppText.ClaudeLimitsSetting);
        AutomationProperties.SetAutomationId(claudeLimits, "ClaudeLimitsSetting");
        claudeLimits.Toggled += async (_, _) =>
        {
            ClaudeLimitsSettingsService.SetEnabled(claudeLimits.IsOn);
            await RefreshClaudeLimitsAsync();
        };
        content.Children.Add(claudeLimits);
        content.Children.Add(new TextBlock
        {
            Text = AppText.ClaudeLimitsSettingDetail,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["PanelMuted"],
            FontSize = 12,
        });
        content.Children.Add(new TextBlock { Text = AppText.FormatResource("Version", AppVersion.Current) });

        ScrollViewer settingsScroll = new()
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            Padding = new Thickness(0, 0, 12, 4),
        };
        AutomationProperties.SetName(settingsScroll, AppText.Settings);
        AutomationProperties.SetAutomationId(settingsScroll, "SettingsScrollViewer");
        XamlRoot dialogRoot = XamlRoot;
        void UpdateSettingsViewport(XamlRoot root, XamlRootChangedEventArgs? args)
        {
            // Reserve the native dialog title, margins and fixed Close button in effective pixels.
            settingsScroll.MaxHeight = Math.Max(48, root.Size.Height - 200);
            settingsScroll.MaxWidth = Math.Max(48, Math.Min(560, root.Size.Width - 96));
        }
        UpdateSettingsViewport(dialogRoot, null);

        ContentDialog dialog = new()
        {
            Title = AppText.Settings,
            Content = settingsScroll,
            CloseButtonText = AppText.Close,
            XamlRoot = XamlRoot,
        };

        AutomationProperties.SetAutomationId(dialog, "SettingsDialog");
        dialogRoot.Changed += UpdateSettingsViewport;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            dialogRoot.Changed -= UpdateSettingsViewport;
        }
    }

    public void Shutdown()
    {
        // Saving the scan cache keeps the next launch fast; give it a moment but never hang exit.
        try { _tokenUsageMeter.FlushAsync().Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }

        _isShuttingDown = true;
        _shutdownCancellation.Cancel();
        _usageRefreshTimer.Stop();
        _tokenRefreshTimer.Stop();
        LanguageSettingsService.LanguageChanged -= OnLanguageChanged;
        ClaudeLoginService.Completed -= OnClaudeLoginCompleted;
    }

    private void ApplyLocalization()
    {
        SetCommand(RefreshButton, AppText.Refresh);
        SetCommand(ExportButton, AppText.Resource("Export"));
        SetCommand(OpenUsagePageButton, AppText.Resource("OfficialPage"));
        SetCommand(SettingsButton, AppText.Settings);
        PageTitleText.Text = AppText.Resource("MainTitle");
        UsagePageTab.Header = AppText.Resource("OfficialPage");
        TokenMeterTab.Header = AppText.Resource("Dashboard");
        TokenOverviewTab.Header = AppText.TokenOverview;
        TokenDiagnosticsTab.Header = AppText.TokenDiagnostics;
        TotalTokensLabel.Text = AppText.TotalTokens;
        FastModeTokensLabel.Text = AppText.FastModeTokens;
        WeeklyQuotaHistoryLabel.Text = AppText.WeeklyQuotaHistoryTitle;
        TokenCostLabel.Text = AppText.TokenCost;
        FastModeNoteText.Text = AppText.FastModeNote;
        WeeklyQuotaHistoryNoteText.Text = AppText.WeeklyQuotaHistoryNote;
        RecentExpander.Header = AppText.Resource("Recent");
        FilterButton.Content = AppText.Resource("Filter");
        AutomationProperties.SetName(FilterButton, AppText.Resource("Filter"));
        AutomationProperties.SetName(TokenRangeComboBox, AppText.TokenRange);
        AutomationProperties.SetName(UsageWebView, AppText.OpenUsagePageAutomationName);
        AutomationProperties.SetName(RecentExpander, AppText.Resource("Recent"));
        ToolTipService.SetToolTip(FastMetric, AppText.FastModeNote);
        ToolTipService.SetToolTip(HistoryMetric, AppText.WeeklyQuotaHistoryNote);
        ToolTipService.SetToolTip(CostMetric, AppText.Resource("CostNote"));
        ApplyTokenRangeComboText();
        ViewModel.RefreshLocalization();
        ApplyPanelLocalization();
        _trayIcon?.Update(ViewModel.Snapshot);
        CodexUsageWidgetProvider.UpdateAllFromSnapshot(ViewModel.Snapshot);
    }

    private static void SetCommand(AppBarButton button, string label)
    {
        button.Label = label;
        AutomationProperties.SetName(button, label);
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        DispatcherQueue.TryEnqueue(ApplyLocalization);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        ContentTabs.SelectedItem = TokenMeterTab;
        TokenTabs.SelectedItem = TokenOverviewTab;
        ResizeUsageWebViewToHost();
        Task initialTokenRefresh = RefreshTokenUsageAsync();
        await Task.WhenAll(initialTokenRefresh, RefreshUsageAndTokenAsync());
        ResizeUsageWebViewToHost();
        if (!_isShuttingDown)
        {
            _usageRefreshTimer.Start();
            _tokenRefreshTimer.Start();
        }
    }

    private async void OnUsageRefreshTimerTick(DispatcherQueueTimer sender, object args)
    {
        await RefreshUsageAndTokenAsync();
    }

    private async void OnTokenRefreshTimerTick(DispatcherQueueTimer sender, object args)
    {
        ViewModel.RefreshLocalization();
        _trayIcon?.Update(ViewModel.Snapshot);
        SnapshotChanged?.Invoke(this, ViewModel.Snapshot);
        await RefreshTokenUsageAsync();
    }

    private async void OnRefreshClicked(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private async void OnOpenUsagePageClicked(object sender, RoutedEventArgs e)
    {
        await OpenUsagePageAsync();
    }

    private async void OnSettingsClicked(object sender, RoutedEventArgs e)
    {
        await ShowSettingsDialogAsync();
    }

    private void OnUsageWebViewHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ResizeUsageWebViewToHost();
    }

    private void OnContentTabsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(ContentTabs.SelectedItem as TabViewItem, UsagePageTab))
        {
            ResizeUsageWebViewToHost();
        }
    }

    private async void OnTokenRangeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TokenRangeComboBox.SelectedItem is not ComboBoxItem item
            || item.Tag is not string rawRange
            || !Enum.TryParse(rawRange, out TokenUsageRange range)
            || ViewModel.TokenRange == range)
        {
            return;
        }

        if (range == TokenUsageRange.Custom)
        {
            await ShowFiltersAsync(customDates: true);
            return;
        }
        ViewModel.Filter = ViewModel.Filter with { From = null, Through = null };
        ViewModel.TokenRange = range;
        TokenMeterSettingsService.SetRange(range);
        await RefreshTokenUsageAsync(ViewModel.Snapshot);
    }

    private async Task EnsureWebViewAsync()
    {
        if (_isWebViewReady)
        {
            return;
        }

        Directory.CreateDirectory(ViewModel.WebViewDataFolder);
        CoreWebView2Environment environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, ViewModel.WebViewDataFolder, null);
        await UsageWebView.EnsureCoreWebView2Async(environment);
        UsageWebView.CoreWebView2.NavigationCompleted += OnCoreNavigationCompleted;
        _isWebViewReady = true;
        ResizeUsageWebViewToHost();
    }

    private void ResizeUsageWebViewToHost()
    {
        double width = UsageWebViewHost.ActualWidth;
        double height = UsageWebViewHost.ActualHeight;
        if (width > 1)
        {
            UsageWebView.Width = width;
        }

        if (height > 1)
        {
            UsageWebView.Height = height;
        }
    }

    private async Task<bool> NavigateToUsagePageAsync()
    {
        TaskCompletionSource<bool> navigationCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            UsageWebView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
            navigationCompletion.TrySetResult(args.IsSuccess);
        }

        UsageWebView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
        UsageWebView.CoreWebView2.Navigate(AppText.UsageUrl);

        try
        {
            return await navigationCompletion.Task.WaitAsync(TimeSpan.FromSeconds(45));
        }
        catch (TimeoutException)
        {
            UsageWebView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
            return false;
        }
    }

    private async void OnCoreNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_isUsageRefreshInProgress || !args.IsSuccess || (ViewModel.Snapshot.Source == "app-server" && ViewModel.Snapshot.HasLimits))
        {
            return;
        }

        try { ApplySnapshot(await CaptureUsageSnapshotAsync()); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning("Web quota refresh failed: {0}", ex.GetType().Name);
            ApplySnapshot(UsageSnapshot.Unknown(DateTimeOffset.Now) with { RefreshError = "NetworkError" });
        }
    }

    private async Task<UsageSnapshot> CaptureUsageSnapshotAsync()
    {
        DateTimeOffset startedAt = DateTimeOffset.Now;
        UsageSnapshot latestSnapshot = UsageSnapshot.Unknown(startedAt);
        UsageSnapshot bestSnapshot = latestSnapshot;

        while (!_isShuttingDown && DateTimeOffset.Now - startedAt < UsageRenderTimeout)
        {
            string visibleText = await ReadVisiblePageTextAsync();
            latestSnapshot = _parser.Parse(visibleText, DateTimeOffset.Now);
            if (IsBetterSnapshot(latestSnapshot, bestSnapshot))
            {
                bestSnapshot = latestSnapshot;
            }

            if (IsReadySnapshot(latestSnapshot, visibleText))
            {
                return latestSnapshot;
            }

            await Task.Delay(UsageRenderPollInterval);
        }

        return bestSnapshot.Status == UsageStatus.Unknown ? latestSnapshot : bestSnapshot;
    }

    private static bool IsReadySnapshot(UsageSnapshot snapshot, string visibleText)
    {
        return snapshot.Status switch
        {
            UsageStatus.Available => snapshot.PercentRemaining is not null
                || !string.IsNullOrWhiteSpace(snapshot.RemainingText)
                || !string.IsNullOrWhiteSpace(snapshot.ResetText),
            UsageStatus.LimitReached => HasExplicitLimitReachedText(visibleText),
            UsageStatus.LoginRequired or UsageStatus.Unsupported => true,
            _ => false,
        };
    }

    private static bool IsBetterSnapshot(UsageSnapshot candidate, UsageSnapshot current)
    {
        return SnapshotScore(candidate) > SnapshotScore(current);
    }

    private static int SnapshotScore(UsageSnapshot snapshot)
    {
        int score = snapshot.Status switch
        {
            UsageStatus.Available => 60,
            UsageStatus.LoginRequired or UsageStatus.Unsupported => 50,
            UsageStatus.LimitReached => 30,
            _ => 0,
        };

        if (snapshot.PercentRemaining is not null)
        {
            score += 20;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ResetText))
        {
            score += 10;
        }

        return score;
    }

    private static bool HasExplicitLimitReachedText(string visibleText)
    {
        return visibleText.Contains("limit reached", StringComparison.OrdinalIgnoreCase)
            || visibleText.Contains("reached your codex limit", StringComparison.OrdinalIgnoreCase)
            || visibleText.Contains("reached the codex limit", StringComparison.OrdinalIgnoreCase)
            || visibleText.Contains("额度已用完", StringComparison.Ordinal)
            || visibleText.Contains("达到限制", StringComparison.Ordinal)
            || visibleText.Contains("已达限制", StringComparison.Ordinal)
            || visibleText.Contains("达到限额", StringComparison.Ordinal)
            || visibleText.Contains("已达限额", StringComparison.Ordinal);
    }

    private async Task<string> ReadVisiblePageTextAsync()
    {
        string scriptResult = await UsageWebView.ExecuteScriptAsync(
            """
            (() => {
                const values = new Set();
                const add = (value) => {
                    if (typeof value !== 'string') {
                        return;
                    }

                    const text = value.replace(/\s+/g, ' ').trim();
                    if (text.length > 0) {
                        values.add(text);
                    }
                };

                add(document.title);

                if (document.body) {
                    add(document.body.innerText || document.body.textContent || '');
                    const isVisible = (element) => {
                        if (!element || typeof element.getBoundingClientRect !== 'function') {
                            return false;
                        }

                        const style = getComputedStyle(element);
                        if (style.display === 'none' || style.visibility === 'hidden' || style.opacity === '0') {
                            return false;
                        }

                        const rect = element.getBoundingClientRect();
                        return rect.width > 0 && rect.height > 0;
                    };
                    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_ELEMENT);
                    let node = walker.currentNode;
                    while (node) {
                        if (isVisible(node)) {
                            add(node.getAttribute && node.getAttribute('aria-label'));
                            add(node.getAttribute && node.getAttribute('title'));
                        }

                        if (node.shadowRoot && isVisible(node)) {
                            add(node.shadowRoot.textContent || '');
                        }

                        node = walker.nextNode();
                    }
                }

                return Array.from(values).join('\n').slice(0, 30000);
            })();
            """);
        string visibleText = JsonSerializer.Deserialize<string>(scriptResult) ?? string.Empty;
        return visibleText;
    }

    private void ApplySnapshot(UsageSnapshot snapshot)
    {
        if (_isShuttingDown)
        {
            return;
        }

        snapshot = UsageSnapshotState.Merge(ViewModel.Snapshot, snapshot);
        ViewModel.ApplySnapshot(snapshot);
        _trayIcon?.Update(snapshot);
        SnapshotChanged?.Invoke(this, snapshot);
    }

    private void ApplyTokenSnapshot(TokenUsageSnapshot snapshot)
    {
        ViewModel.ApplyTokenSnapshot(snapshot);
        SelectTokenRange(snapshot.Range);
        PanelRangeTitle.Text = $"{AppText.PanelRangeTitle} · {AppText.TokenRangeText(snapshot.Range)}";
        _trayIcon?.Update(snapshot);
        TokenSnapshotChanged?.Invoke(this, snapshot);
    }

    private static (TokenUsageWindow? FiveHour, TokenUsageWindow? Weekly) TokenWindowsFor(UsageSnapshot snapshot) =>
    (
        UsageResetTimeFormatter.TryGetFiveHourWindow(snapshot, out TokenUsageWindow fiveHour) ? fiveHour : null,
        UsageResetTimeFormatter.TryGetWeeklyWindow(snapshot, out TokenUsageWindow weekly) ? weekly : null
    );

    private Task<TokenUsageSnapshot> RefreshTokenUsageCoreAsync(UsageSnapshot? usageSnapshot = null)
    {
        (TokenUsageWindow? fiveHourWindow, TokenUsageWindow? weeklyWindow) = TokenWindowsFor(usageSnapshot ?? ViewModel.Snapshot);
        _lastTokenWindows = (fiveHourWindow, weeklyWindow);
        return _tokenUsageMeter.RefreshAsync(ViewModel.TokenRange, AppPaths.PricingCacheFolder, fiveHourWindow, weeklyWindow,
            cancellationToken: _shutdownCancellation.Token, filter: ViewModel.Filter);
    }

    private void SelectTokenRange(TokenUsageRange range)
    {
        foreach (object item in TokenRangeComboBox.Items)
        {
            if (item is ComboBoxItem comboBoxItem
                && comboBoxItem.Tag is string rawRange
                && Enum.TryParse(rawRange, out TokenUsageRange itemRange)
                && itemRange == range)
            {
                TokenRangeComboBox.SelectedItem = comboBoxItem;
                return;
            }
        }
    }

    private void ApplyTokenRangeComboText()
    {
        foreach (object item in TokenRangeComboBox.Items)
        {
            if (item is ComboBoxItem comboBoxItem
                && comboBoxItem.Tag is string rawRange
                && Enum.TryParse(rawRange, out TokenUsageRange range))
            {
                comboBoxItem.Content = AppText.TokenRangeText(range);
            }
        }

        SelectTokenRange(ViewModel.TokenRange);
    }

    private static List<LanguageOption> CreateLanguageOptions()
    {
        return
        [
            new(LanguageMode.System, AppText.FollowSystemLanguage),
            new(LanguageMode.ChineseSimplified, AppText.SimplifiedChinese),
            new(LanguageMode.English, AppText.English),
        ];
    }

    private sealed record LanguageOption(LanguageMode Mode, string DisplayName);
}
