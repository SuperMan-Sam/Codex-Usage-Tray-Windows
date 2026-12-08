using System.Text.Json;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services.TokenMeter;
using Microsoft.Data.Sqlite;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class CodexServiceTierReaderTests
{
    private const string ThreadId = "00000000-0000-0000-0000-000000000001";
    private const string FastTurn = "00000000-0000-0000-0000-000000000002";
    private const string OtherTurn = "00000000-0000-0000-0000-000000000003";

    [TestMethod]
    public void Apply_SameThreadDifferentTurns_DoesNotCarryFastModeForward()
    {
        using Fixture fixture = new();
        fixture.AddSubmission(FastTurn, "Some(Some(\"priority\"))");
        fixture.AddSubmission(OtherTurn, "Some(None)");
        IReadOnlyList<TokenUsageEntry> result = new CodexServiceTierReader().Apply(
            [Entry(FastTurn), Entry(OtherTurn), Entry(FastTurn) with { CodexThreadId = "different-thread" }], fixture.Database);
        Assert.AreEqual("priority", result[0].RequestedServiceTier);
        Assert.IsNull(result[1].RequestedServiceTier);
        Assert.IsNull(result[2].RequestedServiceTier);
    }

    [TestMethod]
    public void Apply_QuotedPromptContainsFakeSettings_UsesOnlyRealMetadata()
    {
        using Fixture fixture = new();
        fixture.AddSubmission(FastTurn, "Some(Some(\"default\"))",
            "thread_settings: ThreadSettingsOverrides { service_tier: Some(Some(\"priority\")) }");
        TokenUsageEntry result = new CodexServiceTierReader().Apply([Entry(FastTurn)], fixture.Database).Single();
        Assert.AreEqual("default", result.RequestedServiceTier);
    }

    [TestMethod]
    public void Apply_TierOnlyOutsideSettings_DoesNotInferMode()
    {
        using Fixture fixture = new();
        fixture.AddSubmission(FastTurn, "Some(Some(\"priority\"))");
        using (SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = fixture.Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE logs SET feedback_log_body = REPLACE(feedback_log_body, 'ThreadSettingsOverrides { service_tier:', 'ThreadSettingsOverrides {} other_settings: { service_tier:')";
            command.ExecuteNonQuery();
        }
        TokenUsageEntry result = new CodexServiceTierReader().Apply([Entry(FastTurn)], fixture.Database).Single();
        Assert.IsNull(result.RequestedServiceTier);
    }

    [TestMethod]
    public void Apply_LogAppendedAfterInitialRead_RefreshesWithoutChangingTokens()
    {
        using Fixture fixture = new();
        fixture.AddSubmission(OtherTurn, "Some(None)");
        CodexServiceTierReader reader = new();
        Assert.IsNull(reader.Apply([Entry(FastTurn)], fixture.Database).Single().RequestedServiceTier);
        fixture.AddSubmission(FastTurn, "Some(Some(\"fast\"))");
        TokenUsageEntry result = reader.Apply([Entry(FastTurn)], fixture.Database).Single();
        Assert.AreEqual("fast", result.RequestedServiceTier);
        Assert.AreEqual(100L, result.Tokens.Total);
    }

    [TestMethod]
    public void Apply_MissingOrInvalidDatabase_KeepsUsageAndUnknownMode()
    {
        using Fixture fixture = new();
        CodexServiceTierReader reader = new();
        Assert.IsNull(reader.Apply([Entry(FastTurn)], fixture.Database + ".missing").Single().RequestedServiceTier);
        File.WriteAllText(fixture.Database, "not a database");
        TokenUsageEntry result = reader.Apply([Entry(FastTurn)], fixture.Database).Single();
        Assert.IsNull(result.RequestedServiceTier);
        Assert.AreEqual(100L, result.Tokens.Total);
    }

    [TestMethod]
    public void Apply_StructuredModeAlreadyPresent_PreservesIt()
    {
        using Fixture fixture = new();
        fixture.AddSubmission(FastTurn, "Some(Some(\"priority\"))");
        TokenUsageEntry result = new CodexServiceTierReader().Apply(
            [Entry(FastTurn) with { RequestedServiceTier = "default" }], fixture.Database).Single();
        Assert.AreEqual("default", result.RequestedServiceTier);
    }

    [TestMethod]
    public async Task ScanAsync_LogAddedWhileRolloutCached_ReclassifiesCachedUsage()
    {
        using Fixture fixture = new();
        fixture.WriteRollout();
        TokenUsageScanner scanner = new();
        TokenUsageScanResult first = await scanner.ScanAsync(fixture.Options);
        Assert.HasCount(3, first.Entries);
        Assert.IsNull(first.Entries[0].RequestedServiceTier);
        fixture.AddSubmission(FastTurn, "Some(Some(\"priority\"))");
        TokenUsageScanResult second = await scanner.ScanAsync(fixture.Options);
        Assert.AreEqual(1, second.CachedFileCount);
        Assert.AreEqual("priority", second.Entries[0].RequestedServiceTier);
        Assert.IsNull(second.Entries[1].RequestedServiceTier);
        Assert.AreEqual("default", second.Entries[2].RequestedServiceTier);
        Assert.AreEqual(first.Entries.Sum(entry => entry.Tokens.Total), second.Entries.Sum(entry => entry.Tokens.Total));
    }

    [TestMethod]
    public void ParseFile_TurnChangesAndDuplicateTotals_AssignsOnlyIncrementalTokensToEachTurn()
    {
        using Fixture fixture = new();
        string path = fixture.WriteRollout();
        TokenFileParseResult result = new TokenUsageFileParser().ParseFile(TokenClientCatalog.All.First(client => client.Id == "codex"), path);
        Assert.IsTrue(result.Succeeded);
        Assert.HasCount(3, result.Entries);
        Assert.AreEqual(ThreadId, result.Entries[0].CodexThreadId);
        Assert.AreEqual(FastTurn, result.Entries[0].TurnId);
        Assert.AreEqual(OtherTurn, result.Entries[1].TurnId);
        Assert.AreEqual(100L, result.Entries[0].Tokens.Total);
        Assert.AreEqual(100L, result.Entries[1].Tokens.Total);
        Assert.IsNull(result.Entries[1].RequestedServiceTier);
        Assert.AreEqual("default", result.Entries[2].RequestedServiceTier);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ParseFile_NextTurnHasNoMode_DoesNotInheritPreviousFastMode(bool taskStartedOnly)
    {
        using Fixture fixture = new();
        string path = fixture.WriteRollout();
        string[] lines = File.ReadAllLines(path);
        lines[1] = JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = FastTurn, service_tier = "priority" } });
        if (taskStartedOnly)
        {
            lines[4] = JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "task_started", turn_id = OtherTurn } });
        }
        File.WriteAllLines(path, lines);
        TokenFileParseResult result = new TokenUsageFileParser().ParseFile(TokenClientCatalog.All.First(client => client.Id == "codex"), path);
        Assert.AreEqual("priority", result.Entries[0].RequestedServiceTier);
        Assert.AreEqual(OtherTurn, result.Entries[1].TurnId);
        Assert.IsNull(result.Entries[1].RequestedServiceTier);
    }

    [TestMethod]
    public void BuildSnapshot_MixedModesClientsAndDates_CountsOnlyRangedCodexTokens()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        TokenUsageEntry entry = Entry(FastTurn) with { Timestamp = now };
        TokenUsageSnapshot result = TokenUsageAggregator.BuildSnapshot(
            [entry with { RequestedServiceTier = "priority" }, entry with { RequestedServiceTier = "FAST" },
             entry with { RequestedServiceTier = "default" }, entry, entry with { RequestedServiceTier = "auto" },
             entry with { RequestedServiceTier = "priority", Client = "claude" },
             entry with { RequestedServiceTier = "priority", Timestamp = now.AddDays(-2) }],
            TokenUsageRange.Today, now, null, 1, 0);
        Assert.AreEqual(600L, result.TotalTokens.Total);
        Assert.AreEqual(200L, result.FastModeTokens.Total);
        Assert.AreEqual(100L, result.StandardModeTokens.Total);
        Assert.AreEqual(200L, result.UnknownModeTokens.Total);
        Assert.AreEqual(40d, result.FastModePercent);
        Assert.AreEqual(0d, TokenUsageSnapshot.Empty(now, TokenUsageRange.Today).FastModePercent);
    }

    private static TokenUsageEntry Entry(string turn) => new("codex", "model", "", ThreadId, null, null,
        DateTimeOffset.Now, new TokenBreakdown(80, 20, 0, 0, 0), 1, null, null, null, null)
    {
        CodexThreadId = ThreadId,
        TurnId = turn,
    };

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "CodexModeTests", Guid.NewGuid().ToString("N"));
        public Fixture() => Directory.CreateDirectory(_root);
        public string Database => Path.Combine(_root, "logs_2.sqlite");
        public TokenUsageScanOptions Options => new()
        {
            HomeDirectory = _root,
            XdgDataDirectory = _root,
            ConfigDirectory = _root,
            EnvironmentOverrides = new(StringComparer.OrdinalIgnoreCase)
            {
                ["CODEX_HOME"] = _root,
                ["HERMES_HOME"] = _root,
                ["CODEBUFF_DATA_DIR"] = _root,
            },
        };

        public void AddSubmission(string turn, string tier, string prompt = "hello")
        {
            using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE IF NOT EXISTS logs (id INTEGER PRIMARY KEY, target TEXT, thread_id TEXT, feedback_log_body TEXT)";
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO logs (target, thread_id, feedback_log_body) VALUES ('codex_core::session::handlers', $thread, $body)";
            command.Parameters.AddWithValue("$thread", ThreadId);
            string quotedPrompt = JsonSerializer.Serialize(prompt, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            command.Parameters.AddWithValue("$body", $"session_loop{{thread_id={ThreadId}}}: Submission sub=Submission {{ id: \"{turn}\", op: TurnInput {{ request: TurnInputRequest {{ input: UserInput {{ text: {quotedPrompt} }}, thread_settings: ThreadSettingsOverrides {{ service_tier: {tier}, collaboration_mode: None }}, start: TurnStartOptions {{}} }} }} }}");
            command.ExecuteNonQuery();
        }

        public string WriteRollout()
        {
            string directory = Path.Combine(_root, "sessions");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "rollout.jsonl");
            string usage100 = """{"type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":80,"output_tokens":20},"last_token_usage":{"input_tokens":80,"output_tokens":20}}}}""";
            File.WriteAllLines(path,
            [
                JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = ThreadId } }),
                JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = FastTurn } }),
                usage100, usage100,
                JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = OtherTurn } }),
                """{"type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":160,"output_tokens":40},"last_token_usage":{"input_tokens":80,"output_tokens":20}}}}""",
                JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = "third", service_tier = "default" } }),
                """{"type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":240,"output_tokens":60},"last_token_usage":{"input_tokens":80,"output_tokens":20}}}}""",
            ]);
            return path;
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
