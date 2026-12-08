using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services.TokenMeter;
using CodexUsageTray.ViewModels;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class UsageInsightsCalculatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 8, 12, 0, 0, TimeSpan.FromHours(11));

    [TestMethod]
    public void LatestSession_UsesNewestEntryAndMeasuresActivity()
    {
        TokenUsageEntry[] entries =
        [
            Entry("codex", "old", Now.AddHours(-3), input: 100, cacheRead: 0),
            Entry("claude", "s1", Now.AddMinutes(-20), input: 1_000, cacheRead: 9_000),
            Entry("claude", "s1", Now.AddMinutes(-17), input: 1_000, cacheRead: 199_000),
            Entry("claude", "s1", Now.AddMinutes(-2), input: 1_000, cacheRead: 9_000),
        ];

        SessionUsageSummary? session = UsageInsightsCalculator.LatestSession(entries);

        Assert.IsNotNull(session);
        Assert.AreEqual("claude", session.Client);
        Assert.AreEqual(3, session.RequestCount);
        Assert.AreEqual(TimeSpan.FromMinutes(18), session.Duration);
        Assert.AreEqual(TimeSpan.FromMinutes(3), session.ActiveTime, "the 15 minute gap is idle time");
        Assert.AreEqual(200_000, session.PeakContextTokens);
        Assert.AreEqual(217_000d / 220_000d, session.CacheHitRate, 1e-9);
    }

    [TestMethod]
    public void LatestSession_RespectsClientFilter()
    {
        TokenUsageEntry[] entries =
        [
            Entry("codex", "c1", Now.AddHours(-1), input: 100, cacheRead: 0),
            Entry("claude", "s1", Now.AddMinutes(-1), input: 100, cacheRead: 0),
        ];

        Assert.AreEqual("c1", UsageInsightsCalculator.LatestSession(entries, "codex")?.SessionId);
    }

    [TestMethod]
    public void Analyze_SharesAreCostWeightedAndScopedToWindow()
    {
        TokenUsageEntry[] entries =
        [
            Entry("codex", "big", Now.AddHours(-1), input: 10_000, cacheRead: 160_000, cost: 3m),
            Entry("codex", "small", Now.AddHours(-2), input: 1_000, cacheRead: 0, cost: 1m, tier: "fast"),
            Entry("codex", "outside", Now.AddDays(-2), input: 500_000, cacheRead: 0, cost: 100m),
        ];

        UsageInsightReport report = UsageInsightsCalculator.Analyze(entries, Now, TimeSpan.FromHours(24));

        Assert.IsTrue(report.CostWeighted);
        Assert.AreEqual(2, report.RequestCount);
        Assert.AreEqual(0.75, Share(report, UsageInsightKind.LargeContext), 1e-9);
        Assert.AreEqual(0.25, Share(report, UsageInsightKind.FastMode), 1e-9);
        Assert.AreEqual(0, Share(report, UsageInsightKind.LongSession));
    }

    [TestMethod]
    public void Analyze_CountsSessionsLongerThanEightHoursAndSubagents()
    {
        TokenUsageEntry[] entries =
        [
            Entry("claude", "long", Now.AddHours(-30), input: 100, cacheRead: 0, cost: 1m),
            Entry("claude", "long", Now.AddHours(-1), input: 100, cacheRead: 0, cost: 1m),
            Entry("claude", "short", Now.AddHours(-1), input: 100, cacheRead: 0, cost: 1m, agent: "a7fe9131"),
        ];

        UsageInsightReport report = UsageInsightsCalculator.Analyze(entries, Now, TimeSpan.FromHours(24));

        Assert.AreEqual(0.5, Share(report, UsageInsightKind.LongSession), 1e-9);
        Assert.AreEqual(0.5, Share(report, UsageInsightKind.Subagent), 1e-9);
    }

    [TestMethod]
    public void Analyze_GroupsByModelWithinOneProject()
    {
        TokenUsageEntry[] entries =
        [
            Entry("codex", "a", Now.AddHours(-1), input: 300, cacheRead: 0, workspace: @"F:\work\one", model: "gpt-5.5"),
            Entry("codex", "b", Now.AddHours(-1), input: 100, cacheRead: 0, workspace: @"F:\work\one", model: "gpt-5.5-mini"),
            Entry("codex", "c", Now.AddHours(-1), input: 900, cacheRead: 0, workspace: @"F:\work\two", model: "gpt-5.5"),
        ];

        UsageInsightReport all = UsageInsightsCalculator.Analyze(entries, Now, TimeSpan.FromHours(24));
        UsageInsightReport one = UsageInsightsCalculator.Analyze(entries, Now, TimeSpan.FromHours(24), workspace: @"F:\work\one");

        Assert.AreEqual("two", all.Groups[0].Label);
        Assert.IsTrue(one.GroupedByModel);
        Assert.AreEqual("gpt-5.5", one.Groups[0].Label);
        Assert.AreEqual(310d / 420d, one.Groups[0].Share, 1e-9);
    }

    [TestMethod]
    public void ChooseTip_PrefersLongContextAdviceForTheSessionClient()
    {
        SessionUsageSummary? session = UsageInsightsCalculator.LatestSession(
            [Entry("claude", "s", Now, input: 1_000, cacheRead: 180_000)]);

        Assert.AreEqual(PanelTipKind.ClaudeLongContext, MainViewModel.ChooseTip(session, null));
    }

    [TestMethod]
    public void ParseFile_CountsEachClaudeRequestOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), $"claude-dedupe-{Guid.NewGuid():N}.jsonl");
        string line = """{"type":"assistant","sessionId":"s1","requestId":"req_1","timestamp":"2026-10-08T01:00:00Z","message":{"id":"msg_1","model":"claude-opus-5-5","usage":{"input_tokens":2,"output_tokens":100,"cache_read_input_tokens":5000,"cache_creation_input_tokens":10,"cache_creation":{"ephemeral_1h_input_tokens":8,"ephemeral_5m_input_tokens":2}}}}""";
        string other = line.Replace("req_1", "req_2").Replace("msg_1", "msg_2");
        File.WriteAllLines(path, [line, line, line, other]);
        try
        {
            TokenClientDefinition claude = TokenClientCatalog.All.First(client => client.Id == "claude");
            TokenFileParseResult result = new TokenUsageFileParser().ParseFile(claude, path);

            Assert.HasCount(2, result.Entries);
            Assert.AreEqual(new TokenBreakdown(2, 100, 5000, 10, 0), result.Entries[0].Tokens, "Anthropic input excludes cache tokens");
            Assert.AreEqual(8, result.Entries[0].CacheWrite1h, "1-hour cache writes are kept for pricing");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ParseFile_CodexItemIdsDoNotReplaceTheSessionId()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rollout-{Guid.NewGuid():N}.jsonl");
        File.WriteAllLines(path,
        [
            """{"timestamp":"2026-10-08T01:00:00Z","type":"session_meta","payload":{"id":"thread-1","cwd":"F:\\work"}}""",
            """{"timestamp":"2026-10-08T01:00:01Z","type":"response_item","payload":{"type":"message","id":"msg_1"}}""",
            """{"timestamp":"2026-10-08T01:00:02Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":100,"output_tokens":5},"last_token_usage":{"input_tokens":100,"output_tokens":5}}}}""",
            """{"timestamp":"2026-10-08T01:00:03Z","type":"response_item","payload":{"type":"reasoning","id":"rs_2"}}""",
            """{"timestamp":"2026-10-08T01:00:04Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":300,"output_tokens":10},"last_token_usage":{"input_tokens":200,"output_tokens":5}}}}""",
        ]);
        try
        {
            TokenClientDefinition codex = TokenClientCatalog.All.First(client => client.Id == "codex");
            TokenFileParseResult result = new TokenUsageFileParser().ParseFile(codex, path);

            Assert.HasCount(2, result.Entries);
            Assert.IsTrue(result.Entries.All(entry => entry.SessionId == "thread-1"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static double Share(UsageInsightReport report, UsageInsightKind kind) =>
        report.Insights.FirstOrDefault(insight => insight.Kind == kind)?.Share ?? 0;

    private static TokenUsageEntry Entry(
        string client,
        string sessionId,
        DateTimeOffset timestamp,
        long input,
        long cacheRead,
        decimal? cost = null,
        string? tier = null,
        string? agent = null,
        string workspace = @"F:\work\project",
        string model = "model")
    {
        return new TokenUsageEntry(client, model, "provider", sessionId, workspace, workspace, timestamp,
            new TokenBreakdown(input, 10, cacheRead, 0, 0), 1, agent, cost, null, null)
        {
            RequestedServiceTier = tier,
        };
    }
}
