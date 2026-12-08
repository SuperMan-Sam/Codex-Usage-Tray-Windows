using System.Text.Json;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.TokenMeter;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class UsageUpdateTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 26, 2, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void Parse_MultipleBuckets_DoesNotMixModelLimitsIntoSharedQuota()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":30,"windowDurationMins":300,"resetsAt":1790388000},"secondary":{"usedPercent":80,"windowDurationMins":10080}},"model":{"primary":{"usedPercent":99,"windowDurationMins":300}}}}
            """);
        UsageSnapshot result = CodexRateLimitsParser.Parse(document.RootElement, Now);
        Assert.AreEqual(70, result.FiveHourLimit!.PercentRemaining);
        Assert.AreEqual(20, result.WeeklyLimit!.PercentRemaining);
        Assert.HasCount(2, result.Buckets);
        Assert.IsTrue(UsageResetTimeFormatter.TryGetResetTime(result.FiveHourLimit, Now, out _));
    }

    [TestMethod]
    public void Parse_MissingWindow_IsUnknownRatherThanZero()
    {
        using JsonDocument document = JsonDocument.Parse("""{"rateLimits":{"primary":null,"secondary":null}}""");
        UsageSnapshot result = CodexRateLimitsParser.Parse(document.RootElement, Now);
        Assert.IsNull(result.PercentRemaining);
        Assert.IsFalse(result.HasLimits);
    }

    [TestMethod]
    public void Parse_NullAndMalformedFields_PreservesValidWeeklyWindow()
    {
        using JsonDocument document = JsonDocument.Parse("""{"rateLimits":{"primary":{"usedPercent":null,"windowDurationMins":300},"secondary":{"usedPercent":64,"windowDurationMins":10080,"resetsAt":null}}}""");
        UsageSnapshot result = CodexRateLimitsParser.Parse(document.RootElement, Now);
        Assert.IsNull(result.FiveHourLimit);
        Assert.AreEqual(36, result.WeeklyLimit!.PercentRemaining);
        Assert.IsNull(result.WeeklyLimit.ResetsAt);
        using JsonDocument nullResult = JsonDocument.Parse("null");
        Assert.IsFalse(CodexRateLimitsParser.Parse(nullResult.RootElement, Now).HasLimits);
    }

    [TestMethod]
    public void Resolve_StaleQuota_UsesUnknownStateWithoutDiscardingValues()
    {
        Assert.AreEqual(TrayIconState.Unknown, TrayIconStateResolver.Resolve(Quota(80), Now.AddMinutes(11)));
        Assert.AreEqual(TrayIconState.Normal, TrayIconStateResolver.Resolve(Quota(80), Now));
    }

    [TestMethod]
    public void Merge_RefreshFailure_PreservesValuesAndOriginalCaptureTime()
    {
        UsageSnapshot original = Quota(75);
        UsageSnapshot result = UsageSnapshotState.Merge(original, UsageSnapshot.Unknown(Now.AddMinutes(6)) with { RefreshError = "NetworkError" });
        Assert.AreEqual(75, result.FiveHourLimit!.PercentRemaining);
        Assert.AreEqual(Now, result.CapturedAt);
        Assert.IsTrue(result.IsStale(Now.AddMinutes(6)));
    }

    [TestMethod]
    public void Merge_AccountChanged_DoesNotKeepAnotherAccountsValues()
    {
        UsageSnapshot result = UsageSnapshotState.Merge(Quota(75) with { AccountKey = "A" },
            UsageSnapshot.Unknown(Now) with { AccountKey = "B", RefreshError = "NetworkError" });
        Assert.IsFalse(result.HasLimits);
    }

    [TestMethod]
    public void Evaluate_ThresholdRecoveryAndStale_DeduplicatesAndSuppressesStale()
    {
        UsageAlertPolicy policy = new();
        Assert.HasCount(0, policy.Evaluate(Quota(50), Now));
        Assert.HasCount(1, policy.Evaluate(Quota(19), Now));
        Assert.HasCount(0, policy.Evaluate(Quota(18), Now));
        Assert.HasCount(1, policy.Evaluate(Quota(9), Now));
        Assert.HasCount(0, policy.Evaluate(Quota(5) with { RefreshError = "NetworkError" }, Now));
        Assert.IsTrue(policy.Evaluate(Quota(100), Now).Single().Recovered);
        Assert.HasCount(0, policy.Evaluate(Quota(19), Now.AddMinutes(1)));
    }

    [TestMethod]
    public void Evaluate_AlreadyLowAtStartup_DoesNotRepeatUntilAnotherThresholdIsCrossed()
    {
        UsageAlertPolicy policy = new();
        Assert.IsEmpty(policy.Evaluate(Quota(19), Now));
        Assert.IsEmpty(policy.Evaluate(Quota(18), Now.AddMinutes(5)));
        Assert.HasCount(1, policy.Evaluate(Quota(9), Now.AddMinutes(5)));
    }

    [TestMethod]
    public void Export_FilteredEntries_MatchesSnapshotAndEscapesSpreadsheetFormulas()
    {
        TokenUsageEntry first = Entry("=project", "model-a", "priority", 100);
        TokenUsageEntry second = Entry("other", "model-b", "default", 200);
        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(new[] { first, second }, TokenUsageRange.Custom, Now,
            null, 1, 0, filter: new TokenUsageFilter(Workspace: "=project", Mode: "fast"));
        Assert.AreEqual(100L, snapshot.TotalTokens.Total);
        string csv = TokenCsvExporter.Export(snapshot.Entries);
        StringAssert.Contains(csv, "\"'=project\"");
        Assert.IsFalse(csv.Contains("model-b", StringComparison.Ordinal));
        Assert.AreEqual(100d, snapshot.ModeCoveragePercent);
    }

    [TestMethod]
    public void Matches_CustomDates_UsesInclusiveLocalDays()
    {
        TokenUsageEntry entry = Entry("p", "m", null, 20);
        DateOnly day = DateOnly.FromDateTime(entry.Timestamp.LocalDateTime);
        Assert.IsTrue(new TokenUsageFilter(day, day).Matches(entry));
        Assert.IsFalse(new TokenUsageFilter(day.AddDays(1), null).Matches(entry));
        Assert.IsFalse(new TokenUsageFilter(null, day.AddDays(-1)).Matches(entry));
    }

    private static UsageSnapshot Quota(int percent) => new("", "", "", percent, Now, UsageStatus.Available)
    {
        FiveHourLimit = new UsageLimitSnapshot("5h", percent, "") { WindowMinutes = 300, ResetsAt = Now.AddHours(2) },
    };

    private static TokenUsageEntry Entry(string project, string model, string? tier, long tokens) =>
        new("codex", model, "openai", "s", project, project, Now, new TokenBreakdown(tokens, 0, 0, 0, 0), 1, null, null, null, null)
        { RequestedServiceTier = tier };
}
