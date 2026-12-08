using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using Microsoft.UI.Dispatching;

namespace CodexUsageTray.Services;

internal sealed class TaskbarWidgetService : IDisposable
{
    private const string WindowClassName = "CodexUsageTray.TaskbarWidget";
    private const int RefreshCommand = 2001;
    private const int OpenUsageCommand = 2002;
    private const int SettingsCommand = 2003;
    private const int ExitCommand = 2004;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WmPaint = 0x000F;
    private const int WmEraseBackground = 0x0014;
    private const int WmDisplayChange = 0x007E;
    private const int WmSettingChange = 0x001A;
    private const int WmDpiChanged = 0x02E0;
    private const int WmRButtonUp = 0x0205;
    private const int WmLButtonDblClk = 0x0203;
    private const int SwHide = 0;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCommand = 0x0100;
    private const uint TpmBottomAlign = 0x0020;
    private const uint AbmGetTaskbarPos = 0x00000005;
    private const uint UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;

    private static readonly ConcurrentDictionary<IntPtr, TaskbarWidgetService> Instances = new();
    private static readonly WindowProcedureDelegate SharedWindowProcedure = HandleWindowMessage;
    private static ushort _windowClass;

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly IntPtr _ownerWindow;
    private readonly Action _showWindow;
    private readonly Func<Task> _refreshAsync;
    private readonly Func<Task> _openUsagePageAsync;
    private readonly Func<Task> _showSettingsAsync;
    private readonly Action _exit;
    private readonly Action<int?> _toggleFlyout;
    private readonly TaskbarModBridge _modBridge = new();
    private readonly DispatcherQueueTimer _positionTimer;
    private CodexUsageTray.Core.Services.ClaudeLimitsSnapshot? _claudeLimits;
    private UsageSnapshot _snapshot = UsageSnapshot.Unknown(DateTimeOffset.Now);
    private IntPtr _windowHandle;
    private bool _disposed;
    private int _lastWidth;
    private int _lastHeight;
    private double _dpiScale = 1;
    private IntPtr _probedTaskbar;
    private TaskbarButtons? _buttons;
    private IReadOnlyList<CodexUsageTray.Core.Services.LiveSpeed.LiveOutputSpeed> _speeds = [];
    private bool _buttonProbeRunning;
    private long _lastButtonProbe;

    public TaskbarWidgetService(
        DispatcherQueue dispatcherQueue,
        IntPtr ownerWindow,
        Action showWindow,
        Func<Task> refreshAsync,
        Func<Task> openUsagePageAsync,
        Func<Task> showSettingsAsync,
        Action exit,
        Action<int?> toggleFlyout)
    {
        _dispatcherQueue = dispatcherQueue;
        _ownerWindow = ownerWindow;
        _showWindow = showWindow;
        _refreshAsync = refreshAsync;
        _openUsagePageAsync = openUsagePageAsync;
        _showSettingsAsync = showSettingsAsync;
        _exit = exit;
        _toggleFlyout = toggleFlyout;

        // The icon lookup asks the package manager; keep that off the UI thread (the mod path may need it first).
        _ = Task.Run(ClientIconProvider.Warm);
        EnsureWindowClass();
        CreateWindow();
        LanguageSettingsService.LanguageChanged += OnLanguageChanged;
        LanguageSettingsService.TaskbarFontSizeChanged += OnTaskbarFontSizeChanged;

        _positionTimer = dispatcherQueue.CreateTimer();
        _positionTimer.Interval = TimeSpan.FromSeconds(3);
        _positionTimer.Tick += OnPositionTimerTick;
        _positionTimer.Start();

        PositionWindow();
    }

    /// <summary>Official Claude limits (opt-in); when present the widget shows a row per client.</summary>
    public void UpdateClaude(CodexUsageTray.Core.Services.ClaudeLimitsSnapshot? limits)
    {
        if (_disposed)
        {
            return;
        }

        _claudeLimits = limits;
        PositionWindow();
        Invalidate();
    }

    /// <summary>The current output speed of each client that is answering; empty while neither is.</summary>
    public void UpdateSpeeds(IReadOnlyList<CodexUsageTray.Core.Services.LiveSpeed.LiveOutputSpeed> speeds)
    {
        if (_disposed)
        {
            return;
        }

        _speeds = speeds;
        PositionWindow();
        Invalidate();
    }

    public void Update(UsageSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        _snapshot = snapshot;
        PositionWindow();
        Invalidate();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        LanguageSettingsService.LanguageChanged -= OnLanguageChanged;
        LanguageSettingsService.TaskbarFontSizeChanged -= OnTaskbarFontSizeChanged;
        _positionTimer.Stop();

        if (_windowHandle != IntPtr.Zero)
        {
            Instances.TryRemove(_windowHandle, out _);
            DestroyWindow(_windowHandle);
            _windowHandle = IntPtr.Zero;
        }
    }

    private static void EnsureWindowClass()
    {
        if (_windowClass != 0)
        {
            return;
        }

        IntPtr instance = GetModuleHandle(null);
        WndClassEx windowClass = new()
        {
            cbSize = Marshal.SizeOf<WndClassEx>(),
            style = 0x0002 | 0x0001,
            lpfnWndProc = SharedWindowProcedure,
            hInstance = instance,
            hCursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = WindowClassName,
        };

        _windowClass = RegisterClassEx(ref windowClass);
        if (_windowClass == 0)
        {
            throw new InvalidOperationException("Could not register taskbar widget window class.");
        }
    }

    private void CreateWindow()
    {
        IntPtr taskbarHandle = FindTaskbar();
        if (taskbarHandle == IntPtr.Zero)
        {
            return;
        }

        _windowHandle = CreateWindowEx(
            WsExTopmost | WsExToolWindow | WsExLayered | WsExNoActivate,
            WindowClassName,
            AppText.AppName,
            WsPopup,
            0,
            0,
            1,
            1,
            IntPtr.Zero,
            IntPtr.Zero,
            GetModuleHandle(null),
            IntPtr.Zero);

        if (_windowHandle == IntPtr.Zero)
        {
            return;
        }

        Instances[_windowHandle] = this;
    }

    private void PositionWindow()
    {
        if (_disposed)
        {
            return;
        }

        if (_windowHandle == IntPtr.Zero)
        {
            CreateWindow();
            if (_windowHandle == IntPtr.Zero)
            {
                return;
            }
        }

        // The Windhawk mod draws the usage inside the taskbar: hand it the rows and stay hidden. The window remains, as
        // the mod's clicks arrive here.
        if (_modBridge.IsModActive)
        {
            ShowWindow(_windowHandle, SwHide);
            _modBridge.Publish(GetRows(), TaskbarRowsBuilder.BuildTooltip(_snapshot, _claudeLimits, _speeds, DateTimeOffset.Now));
            return;
        }

        IntPtr taskbarHandle = FindTaskbar();
        if (taskbarHandle == IntPtr.Zero)
        {
            ShowWindow(_windowHandle, SwHide);
            return;
        }

        if (!TryGetTaskbarRect(taskbarHandle, out Rect taskbarRect))
        {
            ShowWindow(_windowHandle, SwHide);
            return;
        }

        int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;
        if (taskbarHeight <= 0 || taskbarHeight > taskbarRect.Right - taskbarRect.Left)
        {
            ShowWindow(_windowHandle, SwHide);
            return;
        }

        _dpiScale = Math.Max(96, GetDpiForWindow(taskbarHandle)) / 96d;
        int trayLeft = taskbarRect.Right;
        IntPtr trayHandle = FindChildWindow(taskbarHandle, "TrayNotifyWnd");
        if (trayHandle != IntPtr.Zero && GetWindowRect(trayHandle, out Rect trayRect))
        {
            trayLeft = trayRect.Left;
        }

        int taskListRight = taskbarRect.Left;
        foreach (string className in new[] { "MSTaskSwWClass", "MSTaskListWClass", "ReBarWindow32" })
        {
            IntPtr taskListHandle = FindChildWindow(taskbarHandle, className);
            if (taskListHandle != IntPtr.Zero
                && IsWindowVisible(taskListHandle)
                && GetWindowRect(taskListHandle, out Rect taskListRect))
            {
                taskListRight = Math.Max(taskListRight, taskListRect.Right);
            }
        }

        // Windows 11 draws its buttons in XAML and the legacy windows above keep a stale size, so ask UI Automation where
        // they really end. Until the first answer for this taskbar arrives, stay hidden rather than cover a button.
        RequestButtonProbe(taskbarHandle);
        if (_probedTaskbar != taskbarHandle)
        {
            ShowWindow(_windowHandle, SwHide);
            return;
        }

        if (_buttons is { } buttons)
        {
            taskListRight = Math.Max(taskListRight, buttons.Right);
        }

        int margin = Math.Max(4, taskbarHeight / 16);
        double taskbarFontSize = LanguageSettingsService.TaskbarFontSize * _dpiScale;
        int rowCount = Math.Max(2, GetRows().Count);
        // Up to two rows keep the original inset; with speed rows as well, use nearly the full taskbar height.
        int inset = rowCount <= 2 ? Math.Max(4, taskbarHeight / 8) : Math.Max(2, taskbarHeight / 28);
        int maxHeight = Math.Max(20, taskbarHeight - (inset * 2));
        int height = Math.Min(maxHeight, Math.Max(24, (int)Math.Ceiling((taskbarFontSize * rowCount) + 8)));
        // Size the widget for the font CreateFittingFont will actually use; the rows' height caps it below the preferred size.
        double drawnFontSize = Math.Clamp(Math.Min(taskbarFontSize, (height - 4) / (double)rowCount),
            LanguageSettingsService.MinimumTaskbarFontSize * _dpiScale, LanguageSettingsService.MaximumTaskbarFontSize * _dpiScale);
        int desiredWidth = Math.Clamp(MeasureDesiredWidth(drawnFontSize, height), (int)(40 * _dpiScale), (int)(160 * _dpiScale));
        int smallestWidth = MeasureDesiredWidth(LanguageSettingsService.MinimumTaskbarFontSize * _dpiScale, height);

        // Prefer the gap left of the Start/task group (after the Widgets button when it is there), which stays put while
        // windows open and close; otherwise the gap before the notification area. Shrink the text into the gap, and hide
        // rather than cover a taskbar button when even the smallest size does not fit.
        int leftGapStart = (_buttons?.WidgetsRight ?? taskbarRect.Left) + margin;
        int leftGapEnd = (_buttons?.GroupLeft ?? taskbarRect.Left) - margin;
        int rightGapStart = taskListRight + margin;
        int rightGapEnd = trayLeft - margin;
        int width;
        int screenX;
        if (leftGapEnd - leftGapStart >= smallestWidth)
        {
            width = Math.Min(desiredWidth, leftGapEnd - leftGapStart);
            screenX = leftGapStart;
        }
        else if (rightGapEnd - rightGapStart >= smallestWidth)
        {
            width = Math.Min(desiredWidth, rightGapEnd - rightGapStart);
            screenX = rightGapEnd - width;
        }
        else
        {
            ShowWindow(_windowHandle, SwHide);
            return;
        }

        int screenY = taskbarRect.Top + ((taskbarHeight - height) / 2);

        _lastWidth = width;
        _lastHeight = height;
        SetWindowPos(_windowHandle, new IntPtr(-1), screenX, screenY, width, height, SwpShowWindow | SwpNoActivate);
        RenderLayered(screenX, screenY, width, height);
    }

    /// <summary>Re-reads where the taskbar buttons are, at most every two seconds, off the UI thread.</summary>
    private void RequestButtonProbe(IntPtr taskbarHandle)
    {
        long now = Environment.TickCount64;
        if (_buttonProbeRunning || (taskbarHandle == _probedTaskbar && now - _lastButtonProbe < 2000))
        {
            return;
        }

        _buttonProbeRunning = true;
        _lastButtonProbe = now;
        _ = Task.Run(() =>
        {
            ClientIconProvider.Warm();
            return TaskbarButtonProbe.Find(taskbarHandle);
        }).ContinueWith(task => _dispatcherQueue.TryEnqueue(() =>
        {
            _buttonProbeRunning = false;
            TaskbarButtons? buttons = task.IsCompletedSuccessfully ? task.Result : null;
            if (_disposed || (taskbarHandle == _probedTaskbar && buttons == _buttons))
            {
                return;
            }

            _probedTaskbar = taskbarHandle;
            _buttons = buttons;
            PositionWindow();
        }), TaskScheduler.Default);
    }

    private static bool TryGetTaskbarRect(IntPtr taskbarHandle, out Rect rect)
    {
        AppBarData data = new()
        {
            cbSize = Marshal.SizeOf<AppBarData>(),
            hWnd = taskbarHandle,
        };

        if (taskbarHandle == FindWindow("Shell_TrayWnd", null) && SHAppBarMessage(AbmGetTaskbarPos, ref data) != IntPtr.Zero)
        {
            rect = data.rc;
            return true;
        }

        return GetWindowRect(taskbarHandle, out rect);
    }

    private void Paint(IntPtr deviceContext)
    {
        int width = Math.Max(_lastWidth, 1);
        int height = Math.Max(_lastHeight, 1);

        using Graphics graphics = Graphics.FromHdc(deviceContext);
        DrawWidget(graphics, width, height);
    }

    private void RenderLayered(int x, int y, int width, int height)
    {
        if (_windowHandle == IntPtr.Zero || width <= 0 || height <= 0)
        {
            return;
        }

        using Bitmap bitmap = new(width, height, PixelFormat.Format32bppPArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            DrawWidget(graphics, width, height);
        }

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memoryDc = CreateCompatibleDC(screenDc);
        IntPtr bitmapHandle = bitmap.GetHbitmap(Color.FromArgb(0));
        IntPtr oldObject = SelectObject(memoryDc, bitmapHandle);

        try
        {
            Point destination = new() { X = x, Y = y };
            Size size = new() { Width = width, Height = height };
            Point source = new() { X = 0, Y = 0 };
            BlendFunction blend = new()
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha,
            };

            if (!UpdateLayeredWindow(_windowHandle, screenDc, ref destination, ref size, memoryDc, ref source, 0, ref blend, UlwAlpha))
            {
                WriteDebugLog($"UpdateLayeredWindow failed: {Marshal.GetLastWin32Error()}");
            }
        }
        finally
        {
            SelectObject(memoryDc, oldObject);
            DeleteObject(bitmapHandle);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void DrawWidget(Graphics graphics, int width, int height)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        graphics.Clear(Color.Transparent);

        using SolidBrush backgroundBrush = new(Color.FromArgb(238, 31, 31, 31));
        graphics.FillRoundedRectangle(backgroundBrush, new Rectangle(0, 0, width, height), 7);

        DrawStackedUsage(graphics, width, height);
    }

    private void DrawStackedUsage(Graphics graphics, int width, int height)
    {
        IReadOnlyList<TaskbarRow> rows = GetRows();
        using Font font = CreateFittingFont(graphics, width, height, rows.Count, font => MeasureRows(graphics, font, height, rows).Width);
        DrawRows(graphics, rows, font, width, height);
    }

    private IReadOnlyList<TaskbarRow> GetRows() => TaskbarRowsBuilder.Build(_snapshot, _claudeLimits, _speeds, DateTimeOffset.Now);

    // A lead slot (app icon, or a name when the icon is unavailable), then right-aligned columns that line up across rows.
    // A spanning row (the speed) uses the whole width after the lead instead.
    private static RowsLayout MeasureRows(Graphics graphics, Font font, int height, IReadOnlyList<TaskbarRow> rows)
    {
        using StringFormat format = TypographicFormat();
        float Measure(string text) => text.Length == 0 ? 0 : graphics.MeasureString(text, font, int.MaxValue, format).Width;
        float icon = Math.Min(height / (float)rows.Count - 2, font.Size * 1.3f);
        float lead = rows.Max(row => row.IconClient is { } client && ClientIconProvider.Get(client, (int)Math.Round(icon)) is not null ? icon : Measure(row.Lead));
        List<TaskbarRow> gridRows = rows.Where(row => !row.Spans).ToList();
        int count = gridRows.Select(row => row.Cells.Count).DefaultIfEmpty(0).Max();
        float[] columns = Enumerable.Range(0, count)
            .Select(column => gridRows.Where(row => column < row.Cells.Count).Select(row => Measure(row.Cells[column].Text)).DefaultIfEmpty(0).Max())
            .ToArray();
        float span = rows.Where(row => row.Spans).Select(row => Measure(row.Cells[0].Text)).DefaultIfEmpty(0).Max();
        return new RowsLayout(icon, lead, font.Size * 0.4f, columns, span);
    }

    private static void DrawRows(Graphics graphics, IReadOnlyList<TaskbarRow> rows, Font font, int width, int height)
    {
        RowsLayout layout = MeasureRows(graphics, font, height, rows);
        float rowHeight = height / (float)rows.Count;
        float left = Math.Max(3, (width - layout.Width) / 2);
        float bodyLeft = left + layout.Lead + layout.Gap;
        using StringFormat rightAligned = TypographicFormat();
        rightAligned.Alignment = StringAlignment.Far;
        rightAligned.LineAlignment = StringAlignment.Center;
        using StringFormat leftAligned = TypographicFormat();
        leftAligned.LineAlignment = StringAlignment.Center;
        using SolidBrush labelBrush = new(Color.FromArgb(210, 210, 210));
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        for (int index = 0; index < rows.Count; index++)
        {
            TaskbarRow row = rows[index];
            // Nudge the outer rows towards the middle, as the original two-line layout did.
            float top = index * rowHeight + (index == 0 ? 1 : index == rows.Count - 1 ? -1 : 0);
            if (row.IconClient is { } client && ClientIconProvider.Get(client, (int)Math.Round(layout.Icon)) is { } icon)
            {
                graphics.DrawImage(icon, new RectangleF(left + (layout.Lead - layout.Icon) / 2, top + (rowHeight - layout.Icon) / 2, layout.Icon, layout.Icon));
            }
            else
            {
                graphics.DrawString(row.Lead, font, labelBrush, new RectangleF(left, top, layout.Lead + 1, rowHeight), leftAligned);
            }

            if (row.Spans)
            {
                using SolidBrush brush = new(ToneColor(row.Cells[0].Tone));
                graphics.DrawString(row.Cells[0].Text, font, brush, new RectangleF(bodyLeft, top, layout.Body + 1, rowHeight), rightAligned);
                continue;
            }

            float x = bodyLeft + layout.Body - layout.ColumnsWidth;
            for (int column = 0; column < layout.Columns.Length; column++)
            {
                float columnWidth = layout.Columns[column];
                if (columnWidth <= 0)
                {
                    continue;
                }

                if (column < row.Cells.Count)
                {
                    using SolidBrush brush = new(ToneColor(row.Cells[column].Tone));
                    graphics.DrawString(row.Cells[column].Text, font, brush, new RectangleF(x, top, columnWidth + 1, rowHeight), rightAligned);
                }

                x += columnWidth + layout.Gap;
            }
        }
    }

    private int MeasureDesiredWidth(double fontSize, int height)
    {
        try
        {
            using Bitmap bitmap = new(1, 1);
            using Graphics graphics = Graphics.FromImage(bitmap);
            using Font font = new("Segoe UI", (float)fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            return (int)Math.Ceiling(MeasureRows(graphics, font, height, GetRows()).Width + 12);
        }
        catch
        {
            return 72;
        }
    }

    private Font CreateFittingFont(Graphics graphics, int width, int height, int rowCount, Func<Font, float> contentWidth)
    {
        float MinimumFontSize = (float)(LanguageSettingsService.MinimumTaskbarFontSize * _dpiScale);
        float preferredFontSize = (float)(LanguageSettingsService.TaskbarFontSize * _dpiScale);
        float MaximumFontSize = (float)(LanguageSettingsService.MaximumTaskbarFontSize * _dpiScale);
        float maximumFontSize = Math.Clamp(Math.Min(preferredFontSize, (height - 4) / (float)Math.Max(2, rowCount)), MinimumFontSize, MaximumFontSize);
        float availableWidth = Math.Max(1, width - 8);

        for (float size = maximumFontSize; size >= MinimumFontSize; size -= 0.5f)
        {
            Font candidate = new("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
            if (contentWidth(candidate) <= availableWidth)
            {
                return candidate;
            }

            candidate.Dispose();
        }

        return new Font("Segoe UI", MinimumFontSize, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    private static StringFormat TypographicFormat()
    {
        StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone();
        // Three rows can be shorter than a line box; the glyphs still fit, so don't let GDI+ clip them.
        format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
        return format;
    }

    private readonly record struct RowsLayout(float Icon, float Lead, float Gap, float[] Columns, float Span)
    {
        public float ColumnsWidth => Columns.Sum() + Gap * Math.Max(0, Columns.Count(width => width > 0) - 1);

        public float Body => Math.Max(ColumnsWidth, Span);

        public float Width => Lead + Gap + Body;
    }

    // On the widget's own dark background. Speed is not a level, so it gets a neutral blue instead of green/amber/red.
    private static Color ToneColor(TaskbarTone tone)
    {
        return tone switch
        {
            TaskbarTone.Critical => Color.FromArgb(239, 68, 68),
            TaskbarTone.Warning => Color.FromArgb(245, 184, 70),
            TaskbarTone.Good => Color.FromArgb(34, 197, 94),
            TaskbarTone.Speed => Color.FromArgb(125, 180, 255),
            _ => Color.FromArgb(150, 150, 150),
        };
    }

    /// <param name="aboveY">Screen y the menu's bottom edge sits on (the taskbar's top, from the mod); null opens at the cursor.</param>
    private void ShowContextMenu(int? aboveY = null)
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AppendMenu(menu, MfString, RefreshCommand, AppText.Refresh);
            AppendMenu(menu, MfString, OpenUsageCommand, AppText.OpenUsagePage);
            AppendMenu(menu, MfString, SettingsCommand, AppText.Settings);
            AppendMenu(menu, MfSeparator, 0, string.Empty);
            AppendMenu(menu, MfString, ExitCommand, AppText.Exit);

            GetCursorPos(out Point point);
            uint flags = TpmRightButton | TpmReturnCommand;
            if (aboveY is int top)
            {
                // Like the tray's menus: above the taskbar, at the cursor's x.
                point.Y = top;
                flags |= TpmBottomAlign;
            }

            SetForegroundWindow(_windowHandle);
            uint command = TrackPopupMenu(menu, flags, point.X, point.Y, 0, _windowHandle, IntPtr.Zero);
            DispatchMenuCommand(command);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void DispatchMenuCommand(uint command)
    {
        switch (command)
        {
            case RefreshCommand:
                QueueAsync(_refreshAsync);
                break;
            case OpenUsageCommand:
                QueueAsync(_openUsagePageAsync);
                break;
            case SettingsCommand:
                QueueAsync(_showSettingsAsync);
                break;
            case ExitCommand:
                Queue(_exit);
                break;
        }
    }

    /// <summary>A click on the mod's element in the taskbar, which behaves like the tray icon.</summary>
    private void HandleModCommand(TaskbarModCommand command, IntPtr position)
    {
        // The element's centre x and the taskbar's top edge in screen pixels, as signed 16-bit halves (negative on a monitor
        // left of or above the primary).
        int anchorX = unchecked((short)(position.ToInt64() & 0xFFFF));
        int anchorY = unchecked((short)((position.ToInt64() >> 16) & 0xFFFF));
        switch (command)
        {
            case TaskbarModCommand.PresenceChanged:
                _modBridge.Recheck();
                PositionWindow();
                break;
            case TaskbarModCommand.Click:
                Queue(() => _toggleFlyout(anchorX));
                break;
            case TaskbarModCommand.RightClick:
                ShowContextMenu(anchorY);
                break;
            case TaskbarModCommand.DoubleClick:
                Queue(_showWindow);
                break;
        }
    }

    private void Queue(Action action)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                action();
            }
        });
    }

    private void QueueAsync(Func<Task> action)
    {
        _dispatcherQueue.TryEnqueue(async () =>
        {
            if (!_disposed)
            {
                await action();
            }
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            PositionWindow();
            Invalidate();
        });
    }

    private void OnTaskbarFontSizeChanged(object? sender, EventArgs args)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            PositionWindow();
            Invalidate();
        });
    }

    private void OnPositionTimerTick(DispatcherQueueTimer sender, object args)
    {
        PositionWindow();
    }

    private void Invalidate()
    {
        if (_windowHandle != IntPtr.Zero)
        {
            InvalidateRect(_windowHandle, IntPtr.Zero, true);
            UpdateWindow(_windowHandle);
        }
    }

    private static void WriteDebugLog(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataFolder);
            File.AppendAllText(
                Path.Combine(AppPaths.AppDataFolder, "taskbar-widget.log"),
                $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never affect the tray app.
        }
    }

    private static IntPtr HandleWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam)
    {
        if (!Instances.TryGetValue(hwnd, out TaskbarWidgetService? service))
        {
            return DefWindowProc(hwnd, message, wParam, lParam);
        }

        if ((uint)message == TaskbarModBridge.CommandMessage)
        {
            service.HandleModCommand((TaskbarModCommand)wParam.ToInt64(), lParam);
            return IntPtr.Zero;
        }

        switch (message)
        {
            case WmPaint:
                PaintStruct paintStruct = new()
                {
                    rgbReserved = new byte[32],
                };
                IntPtr deviceContext = BeginPaint(hwnd, ref paintStruct);
                service.Paint(deviceContext);
                EndPaint(hwnd, ref paintStruct);
                return IntPtr.Zero;
            case WmEraseBackground:
                return new IntPtr(1);
            case WmDisplayChange:
            case WmSettingChange:
            case WmDpiChanged:
                service.PositionWindow();
                service.Invalidate();
                return IntPtr.Zero;
            case WmRButtonUp:
                service.ShowContextMenu();
                return IntPtr.Zero;
            case WmLButtonDblClk:
                service.Queue(service._showWindow);
                return IntPtr.Zero;
            default:
                return DefWindowProc(hwnd, message, wParam, lParam);
        }
    }

    private IntPtr FindTaskbar()
    {
        IntPtr primary = FindWindow("Shell_TrayWnd", null);
        IntPtr monitor = MonitorFromWindow(_ownerWindow, 2);
        if (primary != IntPtr.Zero && MonitorFromWindow(primary, 2) == monitor) { return primary; }
        IntPtr secondary = IntPtr.Zero;
        while ((secondary = FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            if (MonitorFromWindow(secondary, 2) == monitor) { return secondary; }
        }
        return primary;
    }

    private static IntPtr FindChildWindow(IntPtr parent, string className)
    {
        return FindWindowEx(parent, IntPtr.Zero, className, null);
    }

    private delegate IntPtr WindowProcedureDelegate(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WndClassEx windowClass);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int extendedStyle,
        string className,
        string windowName,
        int style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? windowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hwndInsertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr BeginPaint(IntPtr hwnd, ref PaintStruct paint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct paint);

    [DllImport("user32.dll", EntryPoint = "LoadCursorW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadCursor(IntPtr instance, IntPtr cursorName);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern IntPtr SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr destinationDeviceContext,
        ref Point destination,
        ref Size size,
        IntPtr sourceDeviceContext,
        ref Point source,
        uint colorKey,
        ref BlendFunction blend,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr gdiObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr gdiObject);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, uint newItemId, string newItem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rectangle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public int cbSize;
        public int style;
        public WindowProcedureDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr hdc;
        public int fErase;
        public Rect rcPaint;
        public int fRestore;
        public int fIncUpdate;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Rect rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }
}

internal static class GraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle bounds, int radius)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        using GraphicsPath path = new();
        int diameter = Math.Max(1, radius * 2);
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        graphics.FillPath(brush, path);
    }
}
