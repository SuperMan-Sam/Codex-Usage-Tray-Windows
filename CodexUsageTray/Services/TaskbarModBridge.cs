using System.Runtime.InteropServices;
using System.Text;

namespace CodexUsageTray.Services;

/// <summary>
/// Talks to the Windhawk taskbar mod, which draws the usage inside the taskbar itself. While the mod has its element in
/// the taskbar it holds a named mutex; the app then writes what to show to a file the mod watches, and the mod posts
/// <see cref="CommandMessage"/> to the widget window when its element is clicked.
/// </summary>
internal sealed class TaskbarModBridge
{
    public const string MutexName = @"Local\CodexUsageTray.TaskbarMod";
    private const int IconPixels = 64;
    private static readonly TimeSpan PresenceRecheck = TimeSpan.FromSeconds(1);

    private readonly string _folder = Path.Combine(AppPaths.AppDataFolder, "taskbar-mod");
    private string? _lastState;
    private bool _active;
    private long? _checkedAt;

    /// <summary>Posted by the mod: wParam is a <see cref="TaskbarModCommand"/>, lParam the element's centre x and the taskbar's top edge in screen pixels.</summary>
    public static uint CommandMessage { get; } = RegisterWindowMessage("CodexUsageTray.TaskbarModCommand");

    public string StatePath => Path.Combine(_folder, "state.json");

    /// <summary>Whether the mod currently shows the usage in the taskbar, re-checked at most once a second.</summary>
    public bool IsModActive
    {
        get
        {
            if (_checkedAt is not long checkedAt || Environment.TickCount64 - checkedAt >= PresenceRecheck.TotalMilliseconds)
            {
                Recheck();
            }

            return _active;
        }
    }

    /// <summary>Checks for the mod now; returns true when it has just appeared, so the caller republishes.</summary>
    public bool Recheck()
    {
        _checkedAt = Environment.TickCount64;
        bool wasActive = _active;
        _active = IsMutexPresent();
        if (_active && !wasActive)
        {
            // A new explorer (or a reloaded mod) has not read anything yet.
            _lastState = null;
        }

        return _active && !wasActive;
    }

    /// <summary>Writes the state for the mod when it changed. Never throws: the floating widget must not depend on it.</summary>
    public void Publish(IReadOnlyList<TaskbarRow> rows, string tooltip)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            string state = TaskbarModState.Serialize(
                rows,
                tooltip,
                LanguageSettingsService.TaskbarFontSize,
                LanguageSettingsService.MinimumTaskbarFontSize,
                LanguageSettingsService.MaximumTaskbarFontSize,
                ExportIcons());
            if (state == _lastState)
            {
                return;
            }

            // Replace in one step so the mod never reads a half-written file.
            string temporary = StatePath + ".tmp";
            File.WriteAllText(temporary, state, new UTF8Encoding(false));
            File.Move(temporary, StatePath, overwrite: true);
            _lastState = state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _lastState = null;
        }
    }

    // Copies of the app icons in a folder explorer can read (the package folders are not meant to be read by others).
    private Dictionary<string, string> ExportIcons()
    {
        Dictionary<string, string> icons = new(StringComparer.Ordinal);
        foreach (string client in new[] { "codex", "claude" })
        {
            string target = Path.Combine(_folder, client + ".png");
            if (!File.Exists(target) && ClientIconProvider.GetAssetPath(client, IconPixels) is { } source)
            {
                try
                {
                    File.Copy(source, target, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }

            if (File.Exists(target))
            {
                icons[client] = target;
            }
        }

        return icons;
    }

    private static bool IsMutexPresent()
    {
        IntPtr handle = OpenMutex(Synchronize, false, MutexName);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        CloseHandle(handle);
        return true;
    }

    private const uint Synchronize = 0x00100000;

    [DllImport("kernel32.dll", EntryPoint = "OpenMutexW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenMutex(uint desiredAccess, bool inheritHandle, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string message);
}

/// <summary>What the mod asks of the app; the values are part of the protocol with the mod.</summary>
internal enum TaskbarModCommand
{
    /// <summary>The mod has just added or removed its element: check for it now rather than at the next poll.</summary>
    PresenceChanged = 0,
    Click = 1,
    RightClick = 2,
    DoubleClick = 3,
}
