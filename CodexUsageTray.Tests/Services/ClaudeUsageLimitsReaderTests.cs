using System.Text.Json;
using CodexUsageTray.Core.Services;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class ClaudeUsageLimitsReaderTests
{
    [TestMethod]
    public void Parse_ReadsEveryWindowWithUtilization()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {
              "five_hour": { "utilization": 4.2, "resets_at": "2026-10-08T06:00:00+00:00" },
              "seven_day": { "utilization": 14, "resets_at": "2026-10-13T05:00:00Z" },
              "seven_day_opus": { "utilization": 0, "resets_at": null },
              "seven_day_oauth_apps": null,
              "extra_usage": { "is_enabled": false }
            }
            """);

        ClaudeLimitsSnapshot snapshot = ClaudeUsageLimitsReader.Parse(document.RootElement, DateTimeOffset.Now);

        Assert.IsNull(snapshot.Error);
        Assert.HasCount(3, snapshot.Limits);
        Assert.AreEqual(("five_hour", 4, 300), (snapshot.Limits[0].Key, snapshot.Limits[0].UsedPercent, snapshot.Limits[0].WindowMinutes));
        Assert.AreEqual(new DateTimeOffset(2026, 10, 13, 5, 0, 0, TimeSpan.Zero), snapshot.Limits[1].ResetsAt);
        Assert.IsNull(snapshot.Limits[1].Scope);
        Assert.AreEqual("Opus", snapshot.Limits[2].Scope);
        Assert.AreEqual(86, ClaudeUsageLimitsReader.ToUsageLimit(snapshot.Limits[1]).PercentRemaining);
    }

    [TestMethod]
    public void Parse_WithoutKnownWindows_ReportsParseError()
    {
        using JsonDocument document = JsonDocument.Parse("""{ "error": { "type": "permission_error" } }""");
        Assert.AreEqual("ParseError", ClaudeUsageLimitsReader.Parse(document.RootElement, DateTimeOffset.Now).Error);
    }

    [TestMethod]
    public void ReadAccessToken_ReadsOnlyTheClaudeTokenAndRespectsExpiry()
    {
        string path = Path.Combine(Path.GetTempPath(), $"claude-credentials-{Guid.NewGuid():N}.json");
        DateTimeOffset now = new(2026, 10, 8, 0, 0, 0, TimeSpan.Zero);
        try
        {
            File.WriteAllText(path, $$"""{ "mcpOAuth": { "x": { "accessToken": "other" } }, "claudeAiOauth": { "accessToken": "fixture-token", "expiresAt": {{now.AddHours(1).ToUnixTimeMilliseconds()}} } }""");
            Assert.AreEqual("fixture-token", ClaudeUsageLimitsReader.ReadAccessToken(path, now, out string? error));
            Assert.IsNull(error);

            Assert.IsNull(ClaudeUsageLimitsReader.ReadAccessToken(path, now.AddHours(2), out error));
            Assert.AreEqual("Expired", error);
            Assert.AreEqual(now.AddHours(1), ClaudeUsageLimitsReader.ReadExpiresAt(path));

            File.WriteAllText(path, $$"""{ "claudeAiOauth": { "accessToken": "fixture-token", "expiresAt": {{now.AddHours(1).ToUnixTimeMilliseconds()}}, "refreshTokenExpiresAt": {{now.AddDays(1).ToUnixTimeMilliseconds()}} } }""");
            Assert.IsNull(ClaudeUsageLimitsReader.ReadAccessToken(path, now.AddHours(2), out error));
            Assert.AreEqual("Expired", error);
            Assert.IsNull(ClaudeUsageLimitsReader.ReadAccessToken(path, now.AddDays(2), out error));
            Assert.AreEqual("LoginRequired", error);

            File.WriteAllText(path, """{ "mcpOAuth": { "x": { "accessToken": "other" } } }""");
            Assert.IsNull(ClaudeUsageLimitsReader.ReadAccessToken(path, now, out error));
            Assert.AreEqual("NotSignedIn", error);
        }
        finally
        {
            File.Delete(path);
        }

        Assert.IsNull(ClaudeUsageLimitsReader.ReadAccessToken(path, now, out string? missing));
        Assert.AreEqual("NotSignedIn", missing);
    }
}
