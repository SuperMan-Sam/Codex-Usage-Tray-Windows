using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.TokenMeter;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class UsageForecastTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void Project_AtCurrentPaceUnderLimit_ReportsPercentAtReset()
    {
        // Weekly window, 2 of 7 days elapsed, 10% used -> 35% by reset.
        UsageForecast? forecast = UsageForecast.Project(10, Now.AddDays(5), 10080, Now);

        Assert.IsNotNull(forecast);
        Assert.IsFalse(forecast.RunsOut);
        Assert.AreEqual(35, forecast.PercentAtReset, 1e-6);
    }

    [TestMethod]
    public void Project_AtCurrentPaceOverLimit_ReportsWhenItRunsOut()
    {
        // 5h window, 2h elapsed, 80% used -> 100% after 2.5h.
        UsageForecast? forecast = UsageForecast.Project(80, Now.AddHours(3), 300, Now);

        Assert.IsNotNull(forecast);
        Assert.IsTrue(forecast.RunsOut);
        Assert.AreEqual(Now.AddMinutes(30), forecast.ExhaustedAt);
    }

    [TestMethod]
    public void Project_WithTooLittleSignal_ReturnsNull()
    {
        Assert.IsNull(UsageForecast.Project(0, Now.AddDays(5), 10080, Now), "nothing used yet");
        Assert.IsNull(UsageForecast.Project(5, Now.AddMinutes(295), 300, Now), "5 minutes into the window");
        Assert.IsNull(UsageForecast.Project(50, Now.AddMinutes(-1), 300, Now), "window already reset");
    }

    [TestMethod]
    public void RecentSessionsAndSession_FindSessionsByClientAndId()
    {
        TokenUsageEntry[] entries =
        [
            Entry("codex", "a", Now.AddHours(-2)),
            Entry("claude", "b", Now.AddHours(-1)),
            Entry("claude", "b", Now.AddMinutes(-30)),
        ];

        IReadOnlyList<SessionReference> sessions = UsageInsightsCalculator.RecentSessions(entries);
        Assert.AreEqual("b", sessions[0].SessionId);
        Assert.AreEqual("codex\na", sessions[1].Key);
        Assert.AreEqual(1, UsageInsightsCalculator.Session(entries, sessions[1].Key)?.RequestCount);
        Assert.AreEqual(2, UsageInsightsCalculator.Session(entries, "claude\nb")?.RequestCount);
        Assert.IsNull(UsageInsightsCalculator.Session(entries, "claude\nmissing"));
    }

    [TestMethod]
    public void TopSessions_ListsTheSessionsBehindAnInsight()
    {
        TokenUsageEntry[] entries =
        [
            Entry("claude", "big", Now.AddHours(-1), cacheRead: 200_000),
            Entry("claude", "big", Now.AddHours(-1), cacheRead: 200_000),
            Entry("claude", "medium", Now.AddHours(-1), cacheRead: 160_000),
            Entry("claude", "small", Now.AddHours(-1), cacheRead: 1_000),
        ];

        IReadOnlyList<SessionShare> top = UsageInsightsCalculator.TopSessions(entries, Now, TimeSpan.FromHours(24), UsageInsightKind.LargeContext);

        CollectionAssert.AreEqual(new[] { "big", "medium" }, top.Select(share => share.Session.SessionId).ToArray());
        Assert.IsTrue(top[0].Share > top[1].Share);
    }

    private static TokenUsageEntry Entry(string client, string session, DateTimeOffset at, long cacheRead = 0) =>
        new(client, "model", "provider", session, @"F:\work", @"F:\work", at, new TokenBreakdown(100, 10, cacheRead, 0, 0), 1, null, null, null, null);
}
