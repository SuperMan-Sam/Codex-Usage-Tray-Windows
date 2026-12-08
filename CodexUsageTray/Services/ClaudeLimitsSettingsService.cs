using System.Text.Json;

namespace CodexUsageTray.Services;

/// <summary>Opt-in for reading the Claude Code sign-in to show official plan limits. Off unless the user turns it on.</summary>
internal static class ClaudeLimitsSettingsService
{
    public static bool Enabled { get; private set; } = ReadEnabled();
    private static string SettingsPath => Path.Combine(AppPaths.AppDataFolder, "claude-limits.json");

    public static void SetEnabled(bool enabled)
    {
        Directory.CreateDirectory(AppPaths.AppDataFolder);
        string temporary = SettingsPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new Settings(enabled)));
        File.Move(temporary, SettingsPath, overwrite: true);
        Enabled = enabled;
    }

    private static bool ReadEnabled()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath))?.Enabled ?? false : false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private sealed record Settings(bool Enabled);
}
