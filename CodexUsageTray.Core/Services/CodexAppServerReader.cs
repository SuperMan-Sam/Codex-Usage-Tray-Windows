using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services;

/// <summary>Read-only, bounded stdio connection; never starts threads or extracts credentials.</summary>
public sealed class CodexAppServerReader
{
    public async Task<UsageSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        string? executable = FindExecutable();
        if (executable is null)
        {
            return Failure("CliUnavailable", now);
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        ProcessStartInfo start = new(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        start.ArgumentList.Add("app-server");
        start.ArgumentList.Add("--listen");
        start.ArgumentList.Add("stdio://");
        using Process process = new() { StartInfo = start };
        string? accountKey = null;
        try
        {
            process.Start();
            // Drain diagnostics without retaining content that may contain account information.
            Task drain = DrainAsync(process.StandardError, timeout.Token);
            await RequestAsync(process, 1, "initialize", new { clientInfo = new { name = "codex_usage_tray", version = "1.3.0" } }, timeout.Token).ConfigureAwait(false);
            await process.StandardInput.WriteLineAsync("{\"method\":\"initialized\"}").ConfigureAwait(false);
            JsonElement account = await RequestAsync(process, 2, "account/read", new { refreshToken = false }, timeout.Token).ConfigureAwait(false);
            if (!account.TryGetProperty("account", out JsonElement identity) || identity.ValueKind == JsonValueKind.Null)
            {
                return Failure("LoginRequired", now);
            }

            if (identity.TryGetProperty("email", out JsonElement email) && email.ValueKind == JsonValueKind.String)
            {
                accountKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.GetString()!.ToLowerInvariant())));
            }

            JsonElement limits = await RequestAsync(process, 3, "account/rateLimits/read", null, timeout.Token).ConfigureAwait(false);
            UsageSnapshot snapshot = CodexRateLimitsParser.Parse(limits, DateTimeOffset.Now, accountKey);
            try
            {
                using CancellationTokenSource usageTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                usageTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                JsonElement usage = await RequestAsync(process, 4, "account/usage/read", null, usageTimeout.Token).ConfigureAwait(false);
                if (usage.TryGetProperty("summary", out JsonElement summary) && summary.ValueKind == JsonValueKind.Object
                    && summary.TryGetProperty("lifetimeTokens", out JsonElement tokens) && tokens.TryGetInt64(out long total) && total >= 0)
                {
                    snapshot = snapshot with { AccountLifetimeTokens = total };
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or InvalidOperationException)
            {
                // The optional account summary must not discard a successful quota read.
            }

            _ = drain;
            return snapshot;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure("NetworkError", now) with { AccountKey = accountKey };
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException or JsonException)
        {
            return Failure(ex is JsonException ? "ParseError" : "NetworkError", now) with { AccountKey = accountKey };
        }
        finally
        {
            timeout.Cancel();
            try { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }
    }

    public static string? FindExecutable()
    {
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) { continue; }
            string direct = Path.Combine(directory, "codex.exe");
            if (File.Exists(direct)) { return direct; }
        }

        string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@openai", "codex", "node_modules", "@openai");
        if (!Directory.Exists(packages)) { return null; }
        try
        {
            string architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
            string package = Path.Combine(packages, "codex-win32-" + architecture);
            return Directory.Exists(package) ? Directory.EnumerateFiles(package, "codex.exe", SearchOption.AllDirectories).FirstOrDefault() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static UsageSnapshot Failure(string error, DateTimeOffset now) => UsageSnapshot.Unknown(now) with
    {
        Source = "app-server", RefreshError = error, LastAttemptAt = now,
        Status = error == "LoginRequired" ? UsageStatus.LoginRequired : UsageStatus.Unknown,
    };

    private static async Task<JsonElement> RequestAsync(Process process, int id, string method, object? parameters, CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, method, @params = parameters }).AsMemory(), cancellationToken).ConfigureAwait(false);
        while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is string line)
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("id", out JsonElement responseId) && responseId.ValueKind == JsonValueKind.Number && responseId.GetInt32() == id)
            {
                if (root.TryGetProperty("result", out JsonElement result)) { return result.Clone(); }
                throw new IOException("App-server request failed.");
            }
        }

        throw new IOException("App-server closed its output.");
    }

    private static async Task DrainAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        try { while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is not null) { } }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
}
