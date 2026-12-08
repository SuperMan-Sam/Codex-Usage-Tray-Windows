using CodexUsageTray.Services;
using CodexUsageTray.Widgets;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace CodexUsageTray;

public partial class App : Application
{
    private MainWindow? _window;
    private TrayFlyoutWindow? _flyout;
    private TrayIconService? _trayIcon;
    private TaskbarWidgetService? _taskbarWidget;
    private LiveSpeedService? _liveSpeed;
    private WidgetProviderRegistrationService? _widgetProviderRegistration;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    public static new App Current => (App)Application.Current;
    public Microsoft.UI.WindowId WindowId => _window?.AppWindow.Id ?? default;

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
            _widgetProviderRegistration = WidgetProviderRegistrationService.TryRegister();
            if (IsWidgetProviderLaunch())
            {
                return;
            }

            _window = new MainWindow();
            _trayIcon = new TrayIconService(
                DispatcherQueue.GetForCurrentThread(),
                _window.WindowHandle,
                ShowWindow,
                RefreshAsync,
                OpenUsagePageAsync,
                ShowSettingsAsync,
                ExitApplication,
                () => ToggleFlyout(null));
            _window.MainPage.AttachTrayIcon(_trayIcon);
            _taskbarWidget = new TaskbarWidgetService(
                DispatcherQueue.GetForCurrentThread(),
                _window.WindowHandle,
                ShowWindow,
                RefreshAsync,
                OpenUsagePageAsync,
                ShowSettingsAsync,
                ExitApplication,
                ToggleFlyout);
            _taskbarWidget.Update(_window.MainPage.ViewModel.Snapshot);
            _window.MainPage.SnapshotChanged += OnSnapshotChanged;
            _window.MainPage.TokenSnapshotChanged += OnTokenSnapshotChanged;
            _window.MainPage.ClaudeLimitsChanged += OnClaudeLimitsChanged;
            _liveSpeed = new LiveSpeedService(DispatcherQueue.GetForCurrentThread());
            _liveSpeed.SpeedChanged += OnSpeedChanged;
            UsageSnapshotCache.Save(_window.MainPage.ViewModel.Snapshot);
            CodexUsageWidgetProvider.UpdateAllFromSnapshot(_window.MainPage.ViewModel.Snapshot);
            _window.Activate();
        }
        catch (Exception ex)
        {
            WriteCrashLog(ex);
            throw;
        }
    }

    private void ShowWindow()
    {
        _flyout?.HideFlyout();
        _window?.ShowWindow();
    }

    /// <param name="anchorX">Screen x to centre the flyout on (the taskbar mod's element); null for the tray's corner.</param>
    private void ToggleFlyout(int? anchorX)
    {
        if (_window is null)
        {
            return;
        }

        _flyout ??= new TrayFlyoutWindow(_window.MainPage, ShowWindow);
        _flyout.Toggle(anchorX);
    }

    private Task RefreshAsync()
    {
        return _window?.MainPage.RefreshAsync() ?? Task.CompletedTask;
    }

    private async Task OpenUsagePageAsync()
    {
        ShowWindow();

        if (_window is not null)
        {
            await _window.MainPage.OpenUsagePageAsync();
        }
    }

    private async Task ShowSettingsAsync()
    {
        ShowWindow();

        if (_window is not null)
        {
            await _window.MainPage.ShowSettingsDialogAsync();
        }
    }

    private void ExitApplication()
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
        _liveSpeed?.Dispose();
        _liveSpeed = null;
        _taskbarWidget?.Dispose();
        _taskbarWidget = null;
        _widgetProviderRegistration?.Dispose();
        _widgetProviderRegistration = null;
        if (_window is not null)
        {
            _window.MainPage.SnapshotChanged -= OnSnapshotChanged;
            _window.MainPage.TokenSnapshotChanged -= OnTokenSnapshotChanged;
            _window.MainPage.ClaudeLimitsChanged -= OnClaudeLimitsChanged;
        }

        _flyout?.Close();
        _flyout = null;

        _window?.MainPage.Shutdown();
        _window?.CloseForExit();
        Exit();
    }

    private void OnSnapshotChanged(object? sender, CodexUsageTray.Core.Models.UsageSnapshot snapshot)
    {
        UsageSnapshotCache.Save(snapshot);
        _taskbarWidget?.Update(snapshot);
        CodexUsageWidgetProvider.UpdateAllFromSnapshot(snapshot);
    }

    private void OnClaudeLimitsChanged(object? sender, CodexUsageTray.Core.Services.ClaudeLimitsSnapshot? limits)
    {
        _taskbarWidget?.UpdateClaude(limits);
    }

    private void OnSpeedChanged(object? sender, IReadOnlyList<CodexUsageTray.Core.Services.LiveSpeed.LiveOutputSpeed> speeds)
    {
        _taskbarWidget?.UpdateSpeeds(speeds);
    }

    private void OnTokenSnapshotChanged(object? sender, CodexUsageTray.Core.Models.TokenUsageSnapshot snapshot)
    {
        _trayIcon?.Update(snapshot);
    }

    private static bool IsWidgetProviderLaunch()
    {
        return Environment.GetCommandLineArgs()
            .Skip(1)
            .Any(arg => string.Equals(arg, "-Embedding", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "/Embedding", StringComparison.OrdinalIgnoreCase));
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        WriteCrashLog(e.Exception);
    }

    private static void OnCurrentDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            WriteCrashLog(ex);
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog(e.Exception);
    }

    private static void WriteCrashLog(Exception ex)
    {
        Directory.CreateDirectory(AppPaths.AppDataFolder);
        File.AppendAllText(
            Path.Combine(AppPaths.AppDataFolder, "crash.log"),
            $"{DateTimeOffset.Now:O}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
    }
}
