using CodexUsageTray.Core.Services.LiveSpeed;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class ResponseSpeedTrackerTests
{
    [TestMethod]
    public void Claude_MessageSpanningBlocks_IsTimedFromItsRequestToItsLastLine()
    {
        ResponseSpeedTracker tracker = new("claude");
        Assert.IsNull(tracker.Read(ClaudeUser("2026-10-10T12:19:27.000Z")));
        Assert.IsNull(tracker.Read(ClaudeAssistant("2026-10-10T12:19:44.000Z", "msg_a", 1600)));
        Assert.IsNull(tracker.Read(ClaudeAssistant("2026-10-10T12:19:47.000Z", "msg_a", 1600)));
        Assert.IsNull(tracker.Read(ClaudeUser("2026-10-10T12:19:48.000Z")));

        // The next message closes the previous one.
        ResponseSpeed? speed = tracker.Read(ClaudeAssistant("2026-10-10T12:19:55.000Z", "msg_b", 300));

        Assert.IsNotNull(speed);
        Assert.AreEqual("claude", speed.Client);
        Assert.AreEqual(1600, speed.OutputTokens);
        Assert.AreEqual(TimeSpan.FromSeconds(20), speed.Duration);
        Assert.AreEqual(80, speed.TokensPerSecond, 0.001);
    }

    [TestMethod]
    public void Claude_LastMessage_IsReportedOnceQuiet()
    {
        ResponseSpeedTracker tracker = new("claude");
        tracker.Read(ClaudeUser("2026-10-10T12:00:00.000Z"));
        tracker.Read(ClaudeAssistant("2026-10-10T12:00:10.000Z", "msg_a", 500));
        DateTimeOffset end = DateTimeOffset.Parse("2026-10-10T12:00:10.000Z");

        Assert.IsNull(tracker.Flush(end.AddSeconds(1), TimeSpan.FromSeconds(2)));
        ResponseSpeed? speed = tracker.Flush(end.AddSeconds(3), TimeSpan.FromSeconds(2));

        Assert.IsNotNull(speed);
        Assert.AreEqual(50, speed.TokensPerSecond, 0.001);
        Assert.IsNull(tracker.Flush(end.AddSeconds(10), TimeSpan.FromSeconds(2)));
    }

    [TestMethod]
    public void Claude_MessageWithoutKnownRequest_IsSkipped()
    {
        ResponseSpeedTracker tracker = new("claude");
        tracker.Read(ClaudeAssistant("2026-10-10T12:00:10.000Z", "msg_a", 500));

        Assert.IsNull(tracker.Flush(DateTimeOffset.Parse("2026-10-10T12:05:00Z"), TimeSpan.FromSeconds(2)));
    }

    [TestMethod]
    public void Codex_ResponseIsTimedFromLatestToolOutputToItsUsageRecord()
    {
        ResponseSpeedTracker tracker = new("codex");
        Assert.IsNull(tracker.Read(CodexLine("2026-10-10T09:24:58.000Z", "response_item", "{\"type\":\"custom_tool_call_output\"}")));
        Assert.IsNull(tracker.Read(CodexLine("2026-10-10T09:24:59.000Z", "response_item", "{\"type\":\"custom_tool_call_output\"}")));
        Assert.IsNull(tracker.Read(CodexLine("2026-10-10T09:25:05.000Z", "response_item", "{\"type\":\"reasoning\"}")));

        ResponseSpeed? speed = tracker.Read(CodexLine("2026-10-10T09:25:15.000Z", "token_usage_record", "{\"usage\":{\"output_tokens\":800}}"));

        Assert.IsNotNull(speed);
        Assert.AreEqual("codex", speed.Client);
        Assert.AreEqual(TimeSpan.FromSeconds(16), speed.Duration);
        Assert.AreEqual(50, speed.TokensPerSecond, 0.001);

        // A second record without a new request in between has no known start.
        Assert.IsNull(tracker.Read(CodexLine("2026-10-10T09:25:20.000Z", "token_usage_record", "{\"usage\":{\"output_tokens\":100}}")));
    }

    [TestMethod]
    public void Codex_UserMessageStartsARequest()
    {
        ResponseSpeedTracker tracker = new("codex");
        tracker.Read(CodexLine("2026-10-10T09:00:00.000Z", "event_msg", "{\"type\":\"user_message\"}"));

        ResponseSpeed? speed = tracker.Read(CodexLine("2026-10-10T09:00:04.000Z", "token_usage_record", "{\"usage\":{\"output_tokens\":200}}"));

        Assert.AreEqual(50, speed!.TokensPerSecond, 0.001);
    }

    [TestMethod]
    public void Meter_ReportsEachActiveClientFromItsRecentLongResponses()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-10T12:00:00Z");
        OutputSpeedMeter meter = new();
        meter.Add(new ResponseSpeed("codex", now.AddSeconds(-20), 1000, TimeSpan.FromSeconds(20)));
        meter.Add(new ResponseSpeed("claude", now.AddSeconds(-30), 900, TimeSpan.FromSeconds(10)));
        meter.Add(new ResponseSpeed("claude", now.AddSeconds(-5), 300, TimeSpan.FromSeconds(10)));
        meter.Add(new ResponseSpeed("claude", now.AddSeconds(-4), 10, TimeSpan.FromSeconds(5)));

        IReadOnlyList<LiveOutputSpeed> speeds = meter.Current(now, TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(3));

        CollectionAssert.AreEqual(new[] { "claude", "codex" }, speeds.Select(speed => speed.Client).ToArray());
        Assert.AreEqual(60, speeds[0].TokensPerSecond, 0.001); // (900 + 300) / 20 s; the 10-token reply is left out
        Assert.AreEqual(50, speeds[1].TokensPerSecond, 0.001);
        Assert.AreEqual(0, meter.Current(now.AddMinutes(4), TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(3)).Count);
    }

    [TestMethod]
    public void Meter_DropsAClientThatWentQuiet()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-10-10T12:00:00Z");
        OutputSpeedMeter meter = new();
        meter.Add(new ResponseSpeed("codex", now.AddMinutes(-5), 1000, TimeSpan.FromSeconds(20)));
        meter.Add(new ResponseSpeed("claude", now.AddSeconds(-5), 800, TimeSpan.FromSeconds(10)));

        IReadOnlyList<LiveOutputSpeed> speeds = meter.Current(now, TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(3));

        Assert.AreEqual(1, speeds.Count);
        Assert.AreEqual("claude", speeds[0].Client);
    }

    private static string ClaudeUser(string at) =>
        $"{{\"type\":\"user\",\"timestamp\":\"{at}\",\"message\":{{\"role\":\"user\",\"content\":\"hi\"}}}}";

    private static string ClaudeAssistant(string at, string id, int output) =>
        $"{{\"type\":\"assistant\",\"timestamp\":\"{at}\",\"message\":{{\"id\":\"{id}\",\"role\":\"assistant\",\"usage\":{{\"output_tokens\":{output}}}}}}}";

    private static string CodexLine(string at, string type, string payload) =>
        $"{{\"timestamp\":\"{at}\",\"type\":\"{type}\",\"payload\":{payload}}}";
}
