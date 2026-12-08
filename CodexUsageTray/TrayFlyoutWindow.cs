using System.Runtime.InteropServices;
using CodexUsageTray.Controls;
using CodexUsageTray.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace CodexUsageTray;

/// <summary>
/// Compact usage panel shown above the tray icon on a single click. Hides itself when it loses focus,
/// like the system's own tray flyouts.
/// </summary>
public sealed partial class TrayFlyoutWindow : Window
{
    private const double WidthDip = 420;
    private const double MaxHeightDip = 760;
    private const double MarginDip = 12;
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(400);

    private readonly MainPage _page;
    private readonly UsagePanel _panel = new();
    private readonly TextBlock _status = new();
    private readonly Button _refreshButton = new();
    private readonly Button _openButton = new();
    private DateTimeOffset _hiddenAt = DateTimeOffset.MinValue;

    public TrayFlyoutWindow(MainPage page, Action openMainWindow)
    {
        _page = page;
        SystemBackdrop = new DesktopAcrylicBackdrop();
        ExtendsContentIntoTitleBar = true;

        AppWindow.IsShownInSwitchers = false;
        AppWindow.SetIcon("Assets/AppIcon.ico");
        OverlappedPresenter presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.Closing += (sender, args) =>
        {
            args.Cancel = true;
            HideFlyout();
        };

        _panel.ViewModel = page.ViewModel;
        _refreshButton.Click += async (_, _) => await _page.RefreshAsync();
        _openButton.Click += (_, _) =>
        {
            HideFlyout();
            openMainWindow();
        };
        _status.Style = (Style)Application.Current.Resources["PanelMuted"];
        _status.FontSize = 12;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;

        Grid footer = new() { ColumnSpacing = 8, Padding = new Thickness(20, 10, 16, 12) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(_status);
        Grid.SetColumn(_refreshButton, 1);
        Grid.SetColumn(_openButton, 2);
        footer.Children.Add(_refreshButton);
        footer.Children.Add(_openButton);

        Grid root = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ScrollViewer scroll = new()
        {
            Content = new Border { Padding = new Thickness(20, 18, 20, 8), Child = _panel },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        root.Children.Add(scroll);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        Content = root;

        Activated += OnActivated;
        page.ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModels.MainViewModel.UsageSummaryText))
            {
                _status.Text = page.ViewModel.UsageSummaryText;
            }
        };
        LanguageSettingsService.LanguageChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyLocalization);
        ApplyLocalization();
    }

    public void Toggle(int? anchorX = null)
    {
        if (AppWindow.IsVisible)
        {
            HideFlyout();
            return;
        }

        // Clicking the tray icon while open first deactivates (hides) us; don't reopen on that same click.
        if (DateTimeOffset.Now - _hiddenAt < ReopenGuard)
        {
            return;
        }

        ShowFlyout(anchorX);
    }

    public void ShowFlyout(int? anchorX = null)
    {
        _status.Text = _page.ViewModel.UsageSummaryText;
        _panel.SyncFromViewModel();
        PlaceAboveTray(anchorX);
        AppWindow.Show();
        Activate();
        SetForegroundWindow(WindowNative.GetWindowHandle(this));
    }

    public void HideFlyout()
    {
        if (AppWindow.IsVisible)
        {
            AppWindow.Hide();
            _hiddenAt = DateTimeOffset.Now;
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            HideFlyout();
        }
    }

    private void ApplyLocalization()
    {
        Title = AppText.AppName;
        _refreshButton.Content = AppText.Refresh;
        _openButton.Content = AppText.PanelOpenMainWindow;
        AutomationProperties.SetName(_refreshButton, AppText.Refresh);
        AutomationProperties.SetName(_openButton, AppText.PanelOpenMainWindow);
    }

    // Just above the taskbar on the monitor under the cursor: centred on anchorX when given (the taskbar mod's element),
    // else at the bottom-right corner, i.e. above the tray.
    private void PlaceAboveTray(int? anchorX)
    {
        GetCursorPos(out NativePoint cursor);
        DisplayArea display = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest);
        RectInt32 work = display.WorkArea;
        double scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0)
        {
            scale = 1;
        }

        int margin = (int)(MarginDip * scale);
        int width = (int)(WidthDip * scale);
        int height = Math.Min((int)(MaxHeightDip * scale), work.Height - margin * 2);
        int right = work.X + work.Width - width - margin;
        int x = anchorX is int anchor ? Math.Clamp(anchor - width / 2, work.X + margin, Math.Max(work.X + margin, right)) : right;
        int y = work.Y + work.Height - height - margin;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
