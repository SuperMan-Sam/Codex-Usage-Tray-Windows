using Microsoft.Win32;

namespace CodexUsageTray.Services;

internal static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CodexUsageTray";

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    public static void SetEnabled(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (enabled)
        {
            key.SetValue(ValueName, StartupCommand, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    private static string StartupCommand
    {
        get
        {
            // Development layouts keep the launcher above the build output.
            // Resolve from this installation instead of another machine's drive path.
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                string launcher = Path.Combine(directory.FullName, "StartCodexUsageTray.ps1");
                if (File.Exists(launcher))
                {
                    return $"powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{launcher}\"";
                }
            }

            string executablePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "CodexUsageTray.exe");
            return $"\"{executablePath}\"";
        }
    }
}
