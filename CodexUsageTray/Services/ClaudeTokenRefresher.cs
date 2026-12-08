using System.Diagnostics;
using CodexUsageTray.Core.Services;

namespace CodexUsageTray.Services;

/// <summary>
/// The desktop Claude Code app keeps its own sign-in and never refreshes ~/.claude/.credentials.json, so the token
/// there expires after about 8 hours. When it has expired, run the Claude Code CLI once (a one-word Haiku prompt):
/// on start-up the CLI refreshes the token and writes it back. At most one attempt every 10 minutes; the result is
/// logged to claude-token-refresh.log (never the token).
/// </summary>
internal static class ClaudeTokenRefresher
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;

    private static string LogPath => Path.Combine(AppPaths.AppDataFolder, "claude-token-refresh.log");

    /// <summary>Returns true when the credentials file now holds a later expiry than before.</summary>
    public static async Task<bool> TryRefreshAsync(CancellationToken cancellationToken)
    {
        if (!await Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            if (DateTimeOffset.UtcNow - _lastAttempt < MinInterval)
            {
                return false;
            }

            _lastAttempt = DateTimeOffset.UtcNow;
            string? claude = FindClaude();
            if (claude is null)
            {
                Log("未找到 claude 命令行，无法刷新");
                return false;
            }

            string credentials = ClaudeUsageLimitsReader.DefaultCredentialsPath;
            DateTimeOffset? before = ClaudeUsageLimitsReader.ReadExpiresAt(credentials);
            string output = await RunAsync(claude, cancellationToken).ConfigureAwait(false);
            DateTimeOffset? after = ClaudeUsageLimitsReader.ReadExpiresAt(credentials);
            bool refreshed = after is not null && (before is null || after > before);
            Log(refreshed
                ? $"已刷新：{before?.ToLocalTime():MM-dd HH:mm} -> {after?.ToLocalTime():MM-dd HH:mm}"
                : $"未刷新（仍到 {after?.ToLocalTime():MM-dd HH:mm}）：{Truncate(output)}");
            return refreshed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"出错：{ex.GetType().Name} {ex.Message}");
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static string? FindClaude()
    {
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(local))
        {
            return local;
        }

        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            try
            {
                string candidate = Path.Combine(directory.Trim(), "claude.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException) { }
        }

        return null;
    }

    private static async Task<string> RunAsync(string claude, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(AppPaths.AppDataFolder);
        ProcessStartInfo start = new(claude)
        {
            // Run outside any project so no CLAUDE.md or project memory is loaded; the prompt is all it costs.
            WorkingDirectory = AppPaths.AppDataFolder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (string argument in new[] { "-p", "ok", "--model", "haiku", "--no-session-persistence", "--strict-mcp-config" })
        {
            start.ArgumentList.Add(argument);
        }

        RemoveClaudeSessionVariables(start);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("claude did not start");
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RunTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return "超时";
        }

        return $"退出码 {process.ExitCode} {await stdout.ConfigureAwait(false)}{await stderr.ConfigureAwait(false)}";
    }

    /// <summary>
    /// Inherited Claude Code session variables (when the tray was started from a Claude session) would make the CLI
    /// use that host's auth instead of its own sign-in.
    /// </summary>
    public static void RemoveClaudeSessionVariables(ProcessStartInfo start)
    {
        foreach (string name in start.Environment.Keys.Where(IsClaudeSessionVariable).ToList())
        {
            start.Environment.Remove(name);
        }
    }

    private static bool IsClaudeSessionVariable(string name) =>
        name.Equals("CLAUDECODE", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("CLAUDE_CODE_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("CLAUDE_AGENT_SDK_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string text)
    {
        string flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return flat.Length <= 300 ? flat : flat[..300] + "…";
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataFolder);
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}";
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 64 * 1024)
            {
                string[] keep = File.ReadAllLines(LogPath).TakeLast(100).ToArray();
                File.WriteAllLines(LogPath, keep);
            }

            File.AppendAllText(LogPath, line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
