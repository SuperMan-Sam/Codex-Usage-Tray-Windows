using System.ComponentModel;
using CodexUsageTray.Core.Services.TokenMeter;
using CodexUsageTray.Services;
using CodexUsageTray.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace CodexUsageTray.Controls;

/// <summary>The Claude-style usage panel. Shown in the main window and in the tray flyout; both share one view model.</summary>
public sealed partial class UsagePanel : UserControl
{
    private readonly List<Button> _claudeLoginButtons = [];
    private MainViewModel? _viewModel;
    private bool _syncing;

    public UsagePanel()
    {
        InitializeComponent();
        ApplyLocalization();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Set before the panel is loaded.</summary>
    public MainViewModel ViewModel
    {
        get => _viewModel!;
        set
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }

            _viewModel = value;
            Bindings.Update();
            if (IsLoaded)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
                SyncFromViewModel();
            }
        }
    }

    /// <summary>Re-reads selections from the view model, e.g. when the other panel changed them.</summary>
    public void SyncFromViewModel()
    {
        if (_viewModel is null)
        {
            return;
        }

        _syncing = true;
        try
        {
            Select(ClientComboBox, _viewModel.InsightClient ?? string.Empty);
            Select(WindowComboBox, ((int)_viewModel.InsightWindow.TotalHours).ToString(System.Globalization.CultureInfo.InvariantCulture));
            RebuildItems(ProjectComboBox,
                [(null, AppText.PanelAllProjects), .. _viewModel.InsightWorkspaceOptions.Select(workspace => ((string?)workspace, UsageInsightsCalculator.DisplayWorkspace(workspace)))],
                _viewModel.InsightWorkspace);
            RebuildItems(SessionComboBox, _viewModel.SessionOptions.Select(option => (option.Key, option.Label)).ToList(), _viewModel.SelectedSessionKey);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LanguageSettingsService.LanguageChanged += OnLanguageChanged;
        ClaudeLoginService.Completed += OnClaudeLoginChanged;
        UpdateClaudeLoginButton();
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        SyncFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LanguageSettingsService.LanguageChanged -= OnLanguageChanged;
        ClaudeLoginService.Completed -= OnClaudeLoginChanged;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(ApplyLocalization);

    private void ApplyLocalization()
    {
        UsageTitle.Text = AppText.PanelUsageTitle;
        SessionTitle.Text = AppText.PanelSessionTitle;
        BreakdownTitle.Text = AppText.PanelBreakdownTitle;
        InsightTitle.Text = AppText.PanelInsightTitle;
        TipTitle.Text = AppText.PanelTipTitle;
        NoInsightsText.Text = AppText.PanelNoInsights;
        ClientAll.Content = AppText.PanelAllClients;
        Window24h.Content = AppText.PanelWindow24Hours;
        Window7d.Content = AppText.PanelWindow7Days;
        ToolTipService.SetToolTip(CopyButton, AppText.PanelCopy);
        AutomationProperties.SetName(CopyButton, AppText.PanelCopy);
        AutomationProperties.SetName(ClientComboBox, AppText.TokenClient);
        AutomationProperties.SetName(WindowComboBox, AppText.TokenRange);
        AutomationProperties.SetName(ProjectComboBox, AppText.Resource("Project"));
        AutomationProperties.SetName(SessionComboBox, AppText.PanelSessionPicker);
        UpdateClaudeLoginButton();

        // A ComboBox keeps showing the selected item's old text, so re-select after renaming items.
        _syncing = true;
        ClientComboBox.SelectedIndex = -1;
        WindowComboBox.SelectedIndex = -1;
        _syncing = false;
        SyncFromViewModel();
    }

    // Every panel refresh ends by raising SelectedSessionKey, so this is the one hook for list contents.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.SelectedSessionKey) or nameof(MainViewModel.InsightWorkspaceOptions))
        {
            SyncFromViewModel();
        }
    }

    private void UpdateClaudeLoginButton()
    {
        foreach (Button button in _claudeLoginButtons)
        {
            UpdateClaudeLoginButton(button);
        }
    }

    private static void UpdateClaudeLoginButton(Button button)
    {
        bool running = ClaudeLoginService.IsRunning;
        button.Content = running ? AppText.PanelClaudeLoginRunning : AppText.PanelClaudeLogin;
        button.IsEnabled = !running;
        ToolTipService.SetToolTip(button, AppText.PanelClaudeLoginHint);
        AutomationProperties.SetName(button, AppText.PanelClaudeLogin);
    }

    private void OnClaudeLoginButtonLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is Button button)
        {
            _claudeLoginButtons.Add(button);
            UpdateClaudeLoginButton(button);
        }
    }

    private void OnClaudeLoginButtonUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is Button button)
        {
            _claudeLoginButtons.Remove(button);
        }
    }

    private void OnClaudeLoginChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(UpdateClaudeLoginButton);

    private async void OnClaudeLoginClicked(object sender, RoutedEventArgs args)
    {
        Task<bool> login = ClaudeLoginService.RunAsync();
        UpdateClaudeLoginButton();
        if (!await login && sender is Button button)
        {
            button.Content = AppText.PanelClaudeLoginMissing;
        }
    }

    private void OnClientChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncing && _viewModel is not null && ClientComboBox.SelectedItem is ComboBoxItem { Tag: string client })
        {
            _viewModel.InsightClient = client.Length == 0 ? null : client;
        }
    }

    private void OnWindowChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncing && _viewModel is not null && WindowComboBox.SelectedItem is ComboBoxItem { Tag: string hours } && int.TryParse(hours, out int value))
        {
            _viewModel.InsightWindow = TimeSpan.FromHours(value);
        }
    }

    private void OnProjectChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncing && _viewModel is not null && ProjectComboBox.SelectedItem is ComboBoxItem item)
        {
            _viewModel.InsightWorkspace = item.Tag as string;
        }
    }

    private void OnSessionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncing && _viewModel is not null && SessionComboBox.SelectedItem is ComboBoxItem item)
        {
            _viewModel.SelectedSessionKey = item.Tag as string;
        }
    }

    private void OnInsightClicked(object sender, RoutedEventArgs args)
    {
        if (_viewModel is null || sender is not Button { Tag: InsightRow row } button)
        {
            return;
        }

        StackPanel content = new() { Spacing = 2, MinWidth = 260, MaxWidth = 420 };
        content.Children.Add(new TextBlock { Text = AppText.PanelDrillDownTitle, Style = (Style)Application.Current.Resources["PanelMuted"], Margin = new Thickness(0, 0, 0, 6) });
        Flyout flyout = new() { Content = content };
        IReadOnlyList<SessionOption> sessions = _viewModel.SessionsBehind(row.Kind);
        if (sessions.Count == 0)
        {
            content.Children.Add(new TextBlock { Text = AppText.PanelDrillDownEmpty });
        }

        foreach (SessionOption session in sessions)
        {
            Button open = new()
            {
                Content = new TextBlock { Text = session.Label, TextTrimming = TextTrimming.CharacterEllipsis },
                Style = (Style)Application.Current.Resources["PanelRowButton"],
            };
            open.Click += (_, _) =>
            {
                flyout.Hide();
                _viewModel.SelectedSessionKey = session.Key;
            };
            content.Children.Add(open);
        }

        flyout.ShowAt(button);
    }

    private void OnGroupClicked(object sender, RoutedEventArgs args)
    {
        if (_viewModel is not null && sender is Button { Tag: InsightGroupItem { Workspace: string workspace } })
        {
            _viewModel.InsightWorkspace = workspace;
            SyncFromViewModel();
        }
    }

    private async void OnCopyClicked(object sender, RoutedEventArgs args)
    {
        if (_viewModel is null)
        {
            return;
        }

        DataPackage package = new();
        package.SetText(_viewModel.BuildCopyText());
        Clipboard.SetContent(package);
        CopyIcon.Glyph = ""; // check mark
        AutomationProperties.SetName(CopyButton, AppText.PanelCopied);
        await Task.Delay(1500);
        CopyIcon.Glyph = ""; // copy
        AutomationProperties.SetName(CopyButton, AppText.PanelCopy);
    }

    private static void Select(ComboBox combo, string tag)
    {
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (item.Tag as string ?? string.Empty) == tag) ?? combo.Items.FirstOrDefault();
    }

    // Rebuilding while the dropdown is open would close it, so only rebuild when the options really changed.
    private static void RebuildItems(ComboBox combo, IReadOnlyList<(string? Key, string Label)> options, string? selectedKey)
    {
        bool same = combo.Items.Count == options.Count && combo.Items.OfType<ComboBoxItem>()
            .Zip(options, (item, option) => item.Tag as string == option.Key && item.Content as string == option.Label)
            .All(match => match);
        if (!same)
        {
            combo.Items.Clear();
            foreach ((string? key, string label) in options)
            {
                combo.Items.Add(new ComboBoxItem { Content = label, Tag = key });
            }
        }

        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == selectedKey) ?? combo.Items.FirstOrDefault();
    }
}
