using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services;

public sealed record ClaudeLimit(string Key, string? Scope, int UsedPercent, DateTimeOffset? ResetsAt, int WindowMinutes);

public sealed record ClaudeLimitsSnapshot(IReadOnlyList<ClaudeLimit> Limits, string? Error, DateTimeOffset CapturedAt)
{
    public static ClaudeLimitsSnapshot Failure(string error) => new(Array.Empty<ClaudeLimit>(), error, DateTimeOffset.Now);
}

/// <summary>
/// Opt-in only. Reads the Claude Code sign-in token and asks Anthropic for the plan's usage limits — the same
/// numbers Claude Code shows. Only <c>claudeAiOauth.accessToken</c>/<c>expiresAt</c> are read; this class never
/// writes the file (the app lets the Claude Code CLI refresh it) and the token is never logged or sent anywhere but
/// api.anthropic.com. The endpoint is not a
/// documented public API, so any failure degrades to "unavailable" instead of guessing.
/// </summary>
public sealed class ClaudeUsageLimitsReader(HttpClient httpClient)
{
    private static readonly Uri UsageUri = new("https://api.anthropic.com/api/oauth/usage");

    public static string DefaultCredentialsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", ".credentials.json");

    public async Task<ClaudeLimitsSnapshot> ReadAsync(string? credentialsPath = null, CancellationToken cancellationToken = default)
    {
        string? token;
        try
        {
            token = ReadAccessToken(credentialsPath ?? DefaultCredentialsPath, DateTimeOffset.UtcNow, out string? error);
            if (token is null)
            {
                return ClaudeLimitsSnapshot.Failure(error ?? "NotSignedIn");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return ClaudeLimitsSnapshot.Failure("NotSignedIn");
        }

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, UsageUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
            request.Headers.UserAgent.ParseAdd("CodexUsageTray");
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using HttpResponseMessage response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return ClaudeLimitsSnapshot.Failure("Expired");
            }

            if (!response.IsSuccessStatusCode)
            {
                return ClaudeLimitsSnapshot.Failure("NetworkError");
            }

            await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using JsonDocument document = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token).ConfigureAwait(false);
            return Parse(document.RootElement, DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return ClaudeLimitsSnapshot.Failure("NetworkError");
        }
    }

    /// <summary>Returns the token only when present and not expired; never anything else from the file.</summary>
    public static string? ReadAccessToken(string credentialsPath, DateTimeOffset now, out string? error)
    {
        error = null;
        if (!File.Exists(credentialsPath))
        {
            error = "NotSignedIn";
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(credentialsPath));
        if (!document.RootElement.TryGetProperty("claudeAiOauth", out JsonElement oauth) || oauth.ValueKind != JsonValueKind.Object
            || !oauth.TryGetProperty("accessToken", out JsonElement token) || token.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(token.GetString()))
        {
            error = "NotSignedIn";
            return null;
        }

        if (oauth.TryGetProperty("expiresAt", out JsonElement expires) && expires.ValueKind == JsonValueKind.Number
            && expires.TryGetInt64(out long expiresAtMs) && DateTimeOffset.FromUnixTimeMilliseconds(expiresAtMs) <= now)
        {
            // The CLI can renew an expired access token only while the refresh token is still valid (about a month
            // from sign-in); after that it clears the sign-in and the user has to log in again.
            error = oauth.TryGetProperty("refreshTokenExpiresAt", out JsonElement refreshExpires)
                && refreshExpires.ValueKind == JsonValueKind.Number && refreshExpires.TryGetInt64(out long refreshExpiresAtMs)
                && DateTimeOffset.FromUnixTimeMilliseconds(refreshExpiresAtMs) <= now
                    ? "LoginRequired"
                    : "Expired";
            return null;
        }

        return token.GetString();
    }

    /// <summary>The token's expiry, or null when the file or field is missing or unreadable.</summary>
    public static DateTimeOffset? ReadExpiresAt(string credentialsPath)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(credentialsPath));
            return document.RootElement.TryGetProperty("claudeAiOauth", out JsonElement oauth) && oauth.ValueKind == JsonValueKind.Object
                && oauth.TryGetProperty("expiresAt", out JsonElement expires) && expires.ValueKind == JsonValueKind.Number
                && expires.TryGetInt64(out long expiresAtMs)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(expiresAtMs)
                    : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Accepts any top-level window object carrying <c>utilization</c>, e.g. five_hour, seven_day, seven_day_opus.</summary>
    public static ClaudeLimitsSnapshot Parse(JsonElement root, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return ClaudeLimitsSnapshot.Failure("ParseError");
        }

        List<ClaudeLimit> limits = [];
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object
                || !property.Value.TryGetProperty("utilization", out JsonElement utilization)
                || utilization.ValueKind != JsonValueKind.Number || !utilization.TryGetDouble(out double used) || !double.IsFinite(used))
            {
                continue;
            }

            int? windowMinutes = property.Name switch
            {
                "five_hour" => 300,
                string name when name.StartsWith("seven_day", StringComparison.Ordinal) => 10080,
                _ => null,
            };
            if (windowMinutes is null)
            {
                continue;
            }

            string? scope = property.Name.StartsWith("seven_day_", StringComparison.Ordinal)
                ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(property.Name["seven_day_".Length..].Replace('_', ' '))
                : null;
            DateTimeOffset? resetsAt = property.Value.TryGetProperty("resets_at", out JsonElement reset) && reset.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(reset.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed)
                    ? parsed
                    : null;
            limits.Add(new ClaudeLimit(property.Name, scope, (int)Math.Round(Math.Clamp(used, 0, 100)), resetsAt, windowMinutes.Value));
        }

        return limits.Count == 0
            ? ClaudeLimitsSnapshot.Failure("ParseError")
            : new ClaudeLimitsSnapshot(limits.OrderBy(limit => limit.WindowMinutes).ThenBy(limit => limit.Scope is null ? 0 : 1).ToList(), null, now);
    }

    public static UsageLimitSnapshot ToUsageLimit(ClaudeLimit limit) =>
        new(limit.Key, 100 - limit.UsedPercent, string.Empty) { ResetsAt = limit.ResetsAt, WindowMinutes = limit.WindowMinutes };
}
