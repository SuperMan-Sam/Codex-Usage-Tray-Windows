using System.Diagnostics;

namespace CodexUsageTray.Services;

/// <summary>
/// Opens a console running <c>claude auth login --claudeai</c> so the user can sign the Claude Code CLI in again
/// (it opens the browser). The window closes on success and stays open on failure; either way the official
/// limits are re-read once it has closed.
/// </summary>
internal static class ClaudeLoginService
{
    private static int _running;

    /// <summary>Raised on the calling thread after the login console has closed.</summary>
    public static event EventHandler? Completed;

    public static bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>Returns false when the CLI was not found or a login is already open.</summary>
    public static async Task<bool> RunAsync()
    {
        string? claude = ClaudeTokenRefresher.FindClaude();
        if (claude is null || Interlocked.Exchange(ref _running, 1) == 1)
        {
            return false;
        }

        try
        {
            // A GUI process has no console, so the console program gets its own visible window.
            ProcessStartInfo start = new("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = false,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                // cmd's own quoting: /c "<"exe" args || pause>" (ArgumentList would escape with backslashes).
                Arguments = $"/c \"\"{claude}\" auth login --claudeai || pause\"",
            };
            ClaudeTokenRefresher.RemoveClaudeSessionVariables(start);

            using Process process = Process.Start(start) ?? throw new InvalidOperationException("cmd did not start");
            await process.WaitForExitAsync();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            Completed?.Invoke(null, EventArgs.Empty);
        }
    }
}
