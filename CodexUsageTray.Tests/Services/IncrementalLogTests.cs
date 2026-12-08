using CodexUsageTray.Core.Services.TokenMeter;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class IncrementalLogTests
{
    private readonly TokenClientDefinition _client = TokenClientCatalog.All.First(client => client.Id == "codex");

    [TestMethod]
    public void ParseCodexIncrement_AppendedTokens_MatchesFullParseWithLessIo()
    {
        WithFile(path =>
        {
            File.WriteAllText(path, string.Concat(Enumerable.Repeat("{\"type\":\"ignored\"}\n", 5000)) + Row(100));
            TokenUsageFileParser parser = new();
            TokenFileParseResult first = parser.ParseCodexIncrement(_client, path, null);
            File.AppendAllText(path, Row(150));
            TokenFileParseResult appended = parser.ParseCodexIncrement(_client, path, first.Checkpoint);
            TokenFileParseResult full = parser.ParseFile(_client, path);
            Assert.IsTrue(appended.Resumed);
            Assert.IsLessThan(new FileInfo(path).Length / 2, appended.BytesRead);
            CollectionAssert.AreEqual(full.Entries.ToArray(), first.Entries.Concat(appended.Entries).ToArray());
        });
    }

    [TestMethod]
    public void ParseCodexIncrement_ReplacedAndTruncatedFile_Rebuilds()
    {
        WithFile(path =>
        {
            File.WriteAllText(path, Row(100));
            TokenUsageFileParser parser = new();
            TokenFileParseResult first = parser.ParseCodexIncrement(_client, path, null);
            File.WriteAllText(path, Row(200) + Row(250));
            TokenFileParseResult replacement = parser.ParseCodexIncrement(_client, path, first.Checkpoint);
            Assert.IsFalse(replacement.Resumed);
            Assert.AreEqual(250L, replacement.Entries.Sum(entry => entry.Tokens.Total));
            File.WriteAllText(path, Row(50));
            TokenFileParseResult truncated = parser.ParseCodexIncrement(_client, path, replacement.Checkpoint);
            Assert.IsFalse(truncated.Resumed);
            Assert.AreEqual(50L, truncated.Entries.Sum(entry => entry.Tokens.Total));
        });
    }

    [TestMethod]
    public void ParseCodexIncrement_HalfWrittenTail_CompletesWithoutDoubleCounting()
    {
        WithFile(path =>
        {
            File.WriteAllText(path, Row(100));
            TokenUsageFileParser parser = new();
            TokenFileParseResult first = parser.ParseCodexIncrement(_client, path, null);
            string next = Row(150);
            File.AppendAllText(path, next[..40]);
            TokenFileParseResult partial = parser.ParseCodexIncrement(_client, path, first.Checkpoint);
            Assert.IsNull(partial.Checkpoint);
            Assert.IsEmpty(partial.Entries);
            File.AppendAllText(path, next[40..]);
            TokenFileParseResult complete = parser.ParseCodexIncrement(_client, path, partial.Checkpoint);
            Assert.AreEqual(150L, complete.Entries.Sum(entry => entry.Tokens.Total));
        });
    }

    private static string Row(int total) => System.Text.Json.JsonSerializer.Serialize(new
    {
        timestamp = "2026-09-26T00:00:00Z", type = "event_msg",
        payload = new { type = "token_count", info = new { total_token_usage = new { input_tokens = total, output_tokens = 0 } } },
    }) + "\n";

    private static void WithFile(Action<string> test)
    {
        string path = Path.Combine(Path.GetTempPath(), "tray-increment-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try { test(path); }
        finally { File.Delete(path); }
    }
}
