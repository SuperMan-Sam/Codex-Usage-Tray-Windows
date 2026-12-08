using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services.TokenMeter;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class TokenUsageAggregatorTests
{
    [TestMethod]
    public void BuildSnapshot_GroupsByClientAndModelAndFiltersRange()
    {
        DateTimeOffset now = new(2026, 5, 31, 12, 0, 0, TimeSpan.FromHours(10));
        TokenUsageEntry today = Entry("codex", "gpt-5.3-codex", now.AddHours(-1), 100, 0.10m);
        TokenUsageEntry yesterday = Entry("claude", "claude-sonnet-4", now.AddDays(-1), 50, 0.20m);
        TokenUsageEntry old = Entry("codex", "gpt-5.3-codex", now.AddDays(-20), 25, 0.30m);

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(
            [today, yesterday, old],
            TokenUsageRange.Last7Days,
            now,
            null,
            scannedFileCount: 3,
            failedFileCount: 0);

        Assert.AreEqual(150, snapshot.TotalTokens.Total);
        Assert.AreEqual(0.30m, snapshot.KnownCost);
        Assert.HasCount(2, snapshot.ClientSummaries);
        Assert.HasCount(2, snapshot.ModelSummaries);
        Assert.AreEqual("codex", snapshot.ClientSummaries[0].Client);
    }

    [TestMethod]
    public void BuildSnapshot_WhenCostMissing_DoesNotTreatAsZero()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        TokenUsageEntry unknownCost = Entry("codex", "unknown-model", now, 100, null);

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(
            [unknownCost],
            TokenUsageRange.AllHistory,
            now,
            null,
            scannedFileCount: 1,
            failedFileCount: 0);

        Assert.IsNull(snapshot.KnownCost);
        Assert.AreEqual(1, snapshot.UnknownCostEntryCount);
    }

    [TestMethod]
    public void BuildSnapshot_WithFiveHourWindow_CountsOnlyCodexEntriesInsideWindow()
    {
        DateTimeOffset now = new(2026, 5, 31, 10, 0, 0, TimeSpan.FromHours(10));
        TokenUsageWindow window = new(now.AddHours(-2), now.AddHours(3));
        TokenUsageEntry codexInside = Entry("codex", "gpt-5.3-codex", now.AddHours(-1), 100, null);
        TokenUsageEntry codexBefore = Entry("codex", "gpt-5.3-codex", now.AddHours(-3), 50, null);
        TokenUsageEntry claudeInside = Entry("claude", "claude-sonnet-4", now.AddMinutes(-30), 200, null);

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(
            [codexInside, codexBefore, claudeInside],
            TokenUsageRange.AllHistory,
            now,
            null,
            scannedFileCount: 3,
            failedFileCount: 0,
            fiveHourWindow: window);

        Assert.IsTrue(snapshot.HasFiveHourWindow);
        Assert.AreEqual(100, snapshot.FiveHourWindowTokens.Total);
        Assert.AreEqual(1, snapshot.FiveHourWindowMessageCount);
        Assert.AreEqual(window.Start, snapshot.FiveHourWindowStart);
        Assert.AreEqual(window.End, snapshot.FiveHourWindowEnd);
    }

    [TestMethod]
    public void BuildSnapshot_WithWeeklyWindow_CountsOnlyCodexEntriesInsideWindow()
    {
        DateTimeOffset now = new(2026, 6, 1, 10, 0, 0, TimeSpan.FromHours(10));
        TokenUsageWindow window = new(
            new DateTimeOffset(2026, 5, 31, 7, 39, 0, TimeSpan.FromHours(10)),
            new DateTimeOffset(2026, 6, 7, 7, 39, 0, TimeSpan.FromHours(10)));
        TokenUsageEntry codexInside = Entry("codex", "gpt-5.3-codex", now.AddHours(-2), 125, null);
        TokenUsageEntry codexBefore = Entry("codex", "gpt-5.3-codex", window.Start.AddMinutes(-1), 50, null);
        TokenUsageEntry codexFuture = Entry("codex", "gpt-5.3-codex", now.AddMinutes(1), 75, null);
        TokenUsageEntry claudeInside = Entry("claude", "claude-sonnet-4", now.AddHours(-1), 200, null);

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(
            [codexInside, codexBefore, codexFuture, claudeInside],
            TokenUsageRange.AllHistory,
            now,
            null,
            scannedFileCount: 4,
            failedFileCount: 0,
            weeklyWindow: window);

        Assert.IsTrue(snapshot.HasWeeklyWindow);
        Assert.AreEqual(125, snapshot.WeeklyWindowTokens.Total);
        Assert.AreEqual(1, snapshot.WeeklyWindowMessageCount);
        Assert.AreEqual(window.Start, snapshot.WeeklyWindowStart);
        Assert.AreEqual(window.End, snapshot.WeeklyWindowEnd);
    }

    [TestMethod]
    public void BuildSnapshot_CalculatesRecentCodexBurnAndActiveSessionDiagnostics()
    {
        DateTimeOffset now = new(2026, 6, 1, 10, 0, 0, TimeSpan.FromHours(10));
        string activeSource = @"C:\Users\Example\.codex\sessions\active.jsonl";
        TokenUsageEntry recent = Entry("codex", "gpt-5.3-codex", now.AddMinutes(-10), 100, null, sourcePath: activeSource);
        TokenUsageEntry lastHour = Entry("codex", "gpt-5.3-codex", now.AddMinutes(-45), 200, null, sourcePath: activeSource);
        TokenUsageEntry old = Entry("codex", "gpt-5.3-codex", now.AddHours(-2), 300, null, sourcePath: activeSource);
        TokenUsageEntry otherClient = Entry("claude", "claude-sonnet-4", now.AddMinutes(-5), 400, null, sourcePath: activeSource);

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(
            [recent, lastHour, old, otherClient],
            TokenUsageRange.AllHistory,
            now,
            null,
            scannedFileCount: 4,
            failedFileCount: 0);

        Assert.AreEqual(100, snapshot.RecentFifteenMinuteTokens.Total);
        Assert.AreEqual(300, snapshot.RecentHourTokens.Total);
        Assert.HasCount(12, snapshot.RecentHourBuckets);
        Assert.AreEqual(200, snapshot.RecentHourBuckets[3].TotalTokens);
        Assert.AreEqual(100, snapshot.RecentHourBuckets[10].TotalTokens);
        Assert.AreEqual(3, snapshot.ActiveCodexSessionEntryCount);
        Assert.AreEqual(recent.Timestamp, snapshot.LatestCodexEntryAt);
    }

    [TestMethod]
    public void BuildSnapshot_WithWeeklyWindow_BuildsDailyBucketsUntilCaptureTime()
    {
        DateTimeOffset now = new(2026, 6, 3, 10, 0, 0, TimeSpan.FromHours(10));
        TokenUsageWindow window = new(
            new DateTimeOffset(2026, 6, 1, 7, 39, 0, TimeSpan.FromHours(10)),
            new DateTimeOffset(2026, 6, 8, 7, 39, 0, TimeSpan.FromHours(10)));
        TokenUsageEntry firstDay = Entry("codex", "gpt-5.3-codex", window.Start.AddHours(1), 100, null);
        TokenUsageEntry thirdDay = Entry("codex", "gpt-5.3-codex", now.AddMinutes(-5), 200, null);
        TokenUsageEntry future = Entry("codex", "gpt-5.3-codex", now.AddMinutes(5), 400, null);
        TokenUsageEntry otherClient = Entry("claude", "claude-sonnet-4", now.AddMinutes(-10), 800, null);

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(
            [firstDay, thirdDay, future, otherClient],
            TokenUsageRange.AllHistory,
            now,
            null,
            scannedFileCount: 4,
            failedFileCount: 0,
            weeklyWindow: window);

        Assert.HasCount(3, snapshot.WeeklyWindowBuckets);
        Assert.AreEqual(100, snapshot.WeeklyWindowBuckets[0].TotalTokens);
        Assert.AreEqual(0, snapshot.WeeklyWindowBuckets[1].TotalTokens);
        Assert.AreEqual(200, snapshot.WeeklyWindowBuckets[2].TotalTokens);
    }

    [TestMethod]
    public void BuildSnapshot_GroupsCodexWorkspacesAndSessions()
    {
        DateTimeOffset now = new(2026, 6, 1, 10, 0, 0, TimeSpan.FromHours(10));
        TokenUsageEntry oneA = Entry("codex", "gpt-5.3-codex", now.AddMinutes(-30), 100, null, "F:\\One", "session-a");
        TokenUsageEntry oneB = Entry("codex", "gpt-5.3-codex", now.AddMinutes(-20), 200, null, "F:\\One", "session-b");
        TokenUsageEntry two = Entry("codex", "gpt-5.3-codex", now.AddMinutes(-10), 400, null, "F:\\Two", "session-c");
        TokenUsageEntry ignored = Entry("claude", "claude-sonnet-4", now.AddMinutes(-5), 800, null, "F:\\Other", "session-d");

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(
            [oneA, oneB, two, ignored],
            TokenUsageRange.AllHistory,
            now,
            null,
            scannedFileCount: 4,
            failedFileCount: 0);

        Assert.HasCount(2, snapshot.WorkspaceSummaries);
        Assert.AreEqual("F:\\Two", snapshot.WorkspaceSummaries[0].Workspace);
        Assert.AreEqual(400, snapshot.WorkspaceSummaries[0].TotalTokens);
        Assert.AreEqual(2, snapshot.WorkspaceSummaries[1].SessionCount);
        Assert.HasCount(3, snapshot.SessionSummaries);
        Assert.AreEqual("session-c", snapshot.SessionSummaries[0].SessionId);
    }

    [TestMethod]
    public void BuildSnapshot_DailyUsage_SplitsCodexAndClaudeByLocalDayAndIgnoresRange()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        TokenUsageEntry[] entries =
        [
            Entry("codex", "gpt", now.AddMinutes(-1), 100, 1m),
            Entry("claude", "opus", now.AddMinutes(-2), 50, 2m),
            Entry("claude", "opus", now.AddMinutes(-3), 25, 3m),
            Entry("claude", "opus", now.AddDays(-2), 10, 4m),
            Entry("claude", "opus", now.AddDays(-40), 10, 5m),
            Entry("cursor", "other", now.AddMinutes(-1), 999, 9m),
        ];

        TokenUsageSnapshot snapshot = TokenUsageAggregator.BuildSnapshot(entries, TokenUsageRange.Today, now, null, 0, 0);

        DateOnly today = DateOnly.FromDateTime(now.LocalDateTime);
        DailyClientUsage claudeToday = snapshot.DailyUsage.Single(day => day.Day == today && day.Client == "claude");
        Assert.AreEqual(75, claudeToday.Tokens);
        Assert.AreEqual(5m, claudeToday.Cost);
        Assert.AreEqual(2, claudeToday.Requests);
        Assert.IsTrue(snapshot.DailyUsage.Any(day => day.Day == today.AddDays(-2)), "outside the Today range but within 30 days");
        Assert.IsFalse(snapshot.DailyUsage.Any(day => day.Client == "cursor" || day.Day < today.AddDays(-29)));
    }

    [TestMethod]
    public void Prepare_CanBeReusedOnlyForTheSameListRangeFilterAndDay()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        List<TokenUsageEntry> entries = [Entry("codex", "gpt", now.AddMinutes(-1), 100, 1m)];
        TokenUsageAggregator.PreparedUsage prepared = TokenUsageAggregator.Prepare(entries, TokenUsageRange.Today, now, new TokenUsageFilter());

        Assert.IsTrue(prepared.CanReuse(entries, TokenUsageRange.Today, now.AddMinutes(1), new TokenUsageFilter()));
        Assert.IsFalse(prepared.CanReuse([.. entries], TokenUsageRange.Today, now, new TokenUsageFilter()), "a different list means new data");
        Assert.IsFalse(prepared.CanReuse(entries, TokenUsageRange.AllHistory, now, new TokenUsageFilter()));
        Assert.IsFalse(prepared.CanReuse(entries, TokenUsageRange.Today, now, new TokenUsageFilter(Model: "gpt")));
        Assert.IsFalse(prepared.CanReuse(entries, TokenUsageRange.Today, now.AddDays(1), new TokenUsageFilter()));
    }

    private static TokenUsageEntry Entry(
        string client,
        string model,
        DateTimeOffset timestamp,
        long input,
        decimal? cost,
        string? workspace = null,
        string sessionId = "session",
        string sourcePath = "fixture")
    {
        return new TokenUsageEntry(
            client,
            model,
            "openai",
            sessionId,
            workspace,
            workspace,
            timestamp,
            new TokenBreakdown(input, 0, 0, 0, 0),
            1,
            null,
            cost,
            cost is null ? null : "test",
            sourcePath);
    }
}
