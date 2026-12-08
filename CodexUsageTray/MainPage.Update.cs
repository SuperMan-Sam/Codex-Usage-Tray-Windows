using System.Text;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services.TokenMeter;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace CodexUsageTray;

public sealed partial class MainPage
{
    private bool _filterDialogOpen;

    private void OnUsageTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        UsagePageTab.Visibility = Visibility.Collapsed;
        ContentTabs.SelectedItem = TokenMeterTab;
    }

    private async void OnFilterClicked(object sender, RoutedEventArgs args) => await ShowFiltersAsync();

    private async Task ShowFiltersAsync(bool customDates = false)
    {
        if (_filterDialogOpen) { return; }
        _filterDialogOpen = true;
        try
        {
            TokenUsageFilter filter = ViewModel.Filter;
            CheckBox useDates = new() { Content = AppText.Resource("Custom"), IsChecked = customDates || filter.From is not null || filter.Through is not null };
            CalendarDatePicker from = new() { Header = AppText.Resource("From"), Date = ToOffset(filter.From ?? DateOnly.FromDateTime(DateTime.Today.AddDays(-6))) };
            CalendarDatePicker through = new() { Header = AppText.Resource("Through"), Date = ToOffset(filter.Through ?? DateOnly.FromDateTime(DateTime.Today)) };
            ComboBox project = MakeFilter(AppText.Resource("Project"), ViewModel.TokenSnapshot.AvailableProjects.Select(value => new FilterOption(value, value)), filter.Workspace);
            ComboBox model = MakeFilter(AppText.Resource("Model"), ViewModel.TokenSnapshot.AvailableModels.Select(value => new FilterOption(value, value)), filter.Model);
            ComboBox mode = MakeFilter(AppText.Resource("Mode"), new[] { "fast", "standard", "unknown" }.Select(value => new FilterOption(AppText.Resource(value), value)), filter.Mode);
            StackPanel content = new() { Spacing = 12, MaxWidth = 420 };
            TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
            foreach (FrameworkElement element in new FrameworkElement[] { useDates, from, through, project, model, mode, error }) { content.Children.Add(element); }
            AutomationProperties.SetName(useDates, AppText.Resource("Custom"));
            AutomationProperties.SetName(from, AppText.Resource("From"));
            AutomationProperties.SetName(through, AppText.Resource("Through"));
            AutomationProperties.SetAutomationId(project, "ProjectFilter");
            AutomationProperties.SetAutomationId(model, "ModelFilter");
            AutomationProperties.SetAutomationId(mode, "ModeFilter");
            ContentDialog dialog = new()
            {
                XamlRoot = XamlRoot, Title = AppText.Resource("Filter"),
                PrimaryButtonText = AppText.Resource("Apply"), SecondaryButtonText = AppText.Resource("Clear"), CloseButtonText = AppText.Close,
                Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(180, XamlRoot.Size.Height - 230) },
            };
            dialog.PrimaryButtonClick += (_, eventArgs) =>
            {
                if (useDates.IsChecked == true && (from.Date is null || through.Date is null || from.Date.Value.Date > through.Date.Value.Date))
                {
                    eventArgs.Cancel = true;
                    error.Text = AppText.Resource("InvalidDates");
                }
            };
            ContentDialogResult result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None) { SelectTokenRange(ViewModel.TokenRange); return; }
            if (result == ContentDialogResult.Secondary)
            {
                ViewModel.Filter = new();
                if (ViewModel.TokenRange == TokenUsageRange.Custom) { ViewModel.TokenRange = TokenUsageRange.AllHistory; }
            }
            else
            {
                ViewModel.Filter = new TokenUsageFilter(
                    useDates.IsChecked == true ? DateOnly.FromDateTime(from.Date!.Value.Date) : null,
                    useDates.IsChecked == true ? DateOnly.FromDateTime(through.Date!.Value.Date) : null,
                    (project.SelectedItem as FilterOption)?.Value, (model.SelectedItem as FilterOption)?.Value, (mode.SelectedItem as FilterOption)?.Value);
                if (useDates.IsChecked == true) { ViewModel.TokenRange = TokenUsageRange.Custom; }
                else if (ViewModel.TokenRange == TokenUsageRange.Custom) { ViewModel.TokenRange = TokenUsageRange.AllHistory; }
            }
            await RefreshTokenUsageAsync();
        }
        finally { _filterDialogOpen = false; }
    }

    private static DateTimeOffset ToOffset(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(date.ToDateTime(TimeOnly.MinValue)));

    private static ComboBox MakeFilter(string label, IEnumerable<FilterOption> options, string? selected)
    {
        List<FilterOption> values = new() { new FilterOption(AppText.Resource("All"), null) };
        values.AddRange(options);
        ComboBox combo = new()
        {
            Header = label, ItemsSource = values, DisplayMemberPath = nameof(FilterOption.Label),
            SelectedItem = values.FirstOrDefault(option => option.Value == selected) ?? values[0],
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 220,
        };
        AutomationProperties.SetName(combo, label);
        return combo;
    }

    private async void OnExportClicked(object sender, RoutedEventArgs args)
    {
        TokenUsageSnapshot snapshot = ViewModel.TokenSnapshot;
        try
        {
            FileSavePicker picker = new(App.Current.WindowId) { SuggestedFileName = "codex-usage-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
            picker.FileTypeChoices.Add("CSV", new List<string> { ".csv" });
            PickFileResult? selected = await picker.PickSaveFileAsync();
            if (selected is null) { return; }
            string csv = await Task.Run(() => TokenCsvExporter.Export(snapshot.Entries));
            await File.WriteAllTextAsync(selected.Path, csv, new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            await new ContentDialog { XamlRoot = XamlRoot, Content = AppText.Resource("ExportFailed"), CloseButtonText = AppText.Close }.ShowAsync();
        }
    }

    private sealed record FilterOption(string Label, string? Value);
}
