using System.Text.Json;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.LiveSpeed;
using CodexUsageTray.Services;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class TaskbarRowsBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void Build_WithClaudeLimits_ShowsARowPerClientAndBlanksAMissingFiveHourWindow()
    {
        UsageSnapshot codex = Snapshot() with { WeeklyLimit = new UsageLimitSnapshot("primary", 100, string.Empty) };
        ClaudeLimitsSnapshot claude = new(
            [
                new ClaudeLimit("five_hour", null, 7, Now.AddHours(2), 300),
                new ClaudeLimit("seven_day_opus", "Opus", 90, Now.AddDays(3), 10080),
                new ClaudeLimit("seven_day", null, 20, Now.AddDays(3), 10080),
            ],
            null,
            Now);

        IReadOnlyList<TaskbarRow> rows = TaskbarRowsBuilder.Build(codex, claude, [], Now);

        Assert.HasCount(2, rows);
        Assert.AreEqual("codex", rows[0].IconClient);
        CollectionAssert.AreEqual(new[] { string.Empty, "100%" }, rows[0].Cells.Select(cell => cell.Text).ToArray());
        Assert.AreEqual("claude", rows[1].IconClient);
        CollectionAssert.AreEqual(new[] { "93%", "80%" }, rows[1].Cells.Select(cell => cell.Text).ToArray());
        Assert.AreEqual(TaskbarTone.Good, rows[1].Cells[1].Tone);
    }

    [TestMethod]
    public void Build_WithStaleSnapshot_MutesEveryPercent()
    {
        UsageSnapshot codex = Snapshot() with
        {
            FiveHourLimit = new UsageLimitSnapshot("secondary", 5, string.Empty),
            WeeklyLimit = new UsageLimitSnapshot("primary", 50, string.Empty),
            RefreshError = "Network",
        };

        IReadOnlyList<TaskbarRow> rows = TaskbarRowsBuilder.Build(codex, null, [], Now);

        Assert.HasCount(2, rows);
        Assert.IsTrue(rows.SelectMany(row => row.Cells).All(cell => cell.Tone == TaskbarTone.Muted));
        Assert.AreEqual("5%", rows[0].Cells[0].Text);
    }

    [TestMethod]
    public void Build_WithSpeeds_AddsSpanningRowsCodexFirst()
    {
        LiveOutputSpeed[] speeds = [new("claude", 79.4, Now), new("codex", 51, Now)];

        IReadOnlyList<TaskbarRow> rows = TaskbarRowsBuilder.Build(Snapshot(), null, speeds, Now);

        TaskbarRow[] speedRows = rows.Where(row => row.Spans).ToArray();
        CollectionAssert.AreEqual(new[] { "codex", "claude" }, speedRows.Select(row => row.IconClient).ToArray());
        Assert.AreEqual("79 t/s", speedRows[1].Cells.Single().Text);
        Assert.AreEqual(TaskbarTone.Speed, speedRows[1].Cells.Single().Tone);
    }

    [TestMethod]
    public void ToneFor_UsesTheTenAndTwentyPercentThresholds()
    {
        Assert.AreEqual(TaskbarTone.Muted, TaskbarRowsBuilder.ToneFor(-1));
        Assert.AreEqual(TaskbarTone.Critical, TaskbarRowsBuilder.ToneFor(10));
        Assert.AreEqual(TaskbarTone.Warning, TaskbarRowsBuilder.ToneFor(11));
        Assert.AreEqual(TaskbarTone.Warning, TaskbarRowsBuilder.ToneFor(20));
        Assert.AreEqual(TaskbarTone.Good, TaskbarRowsBuilder.ToneFor(21));
    }

    [TestMethod]
    public void BuildTooltip_ListsEachClientsWindows()
    {
        UsageSnapshot codex = Snapshot() with { WeeklyLimit = new UsageLimitSnapshot("primary", 64, string.Empty) { ResetsAt = Now.AddDays(2) } };
        ClaudeLimitsSnapshot claude = new([new ClaudeLimit("five_hour", null, 7, null, 300)], null, Now);

        string[] lines = TaskbarRowsBuilder.BuildTooltip(codex, claude, [], Now).Split(Environment.NewLine);

        StringAssert.StartsWith(lines[0], "Codex");
        StringAssert.Contains(lines[0], "64%");
        StringAssert.StartsWith(lines[1], "Claude");
        StringAssert.Contains(lines[1], "93%");
    }

    [TestMethod]
    public void Serialize_WritesTheRowsTheModRenders()
    {
        TaskbarRow[] rows =
        [
            new("codex", "Codex", [new TaskbarCell(string.Empty, TaskbarTone.Muted), new TaskbarCell("15%", TaskbarTone.Warning)]),
            new("claude", "Claude", [new TaskbarCell("80 t/s", TaskbarTone.Speed)], Spans: true),
        ];
        Dictionary<string, string> icons = new() { ["codex"] = @"C:\icons\codex.png" };

        using JsonDocument document = JsonDocument.Parse(TaskbarModState.Serialize(rows, "tip", 11, 7, 28, icons));
        JsonElement root = document.RootElement;

        Assert.AreEqual(TaskbarModState.Version, root.GetProperty("version").GetInt32());
        Assert.AreEqual(11, root.GetProperty("fontSize").GetDouble());
        Assert.AreEqual("tip", root.GetProperty("tooltip").GetString());
        Assert.AreEqual(@"C:\icons\codex.png", root.GetProperty("icons").GetProperty("codex").GetString());
        JsonElement first = root.GetProperty("rows")[0];
        Assert.AreEqual("codex", first.GetProperty("icon").GetString());
        Assert.IsFalse(first.GetProperty("span").GetBoolean());
        Assert.AreEqual("warning", first.GetProperty("cells")[1].GetProperty("tone").GetString());
        Assert.IsTrue(root.GetProperty("rows")[1].GetProperty("span").GetBoolean());
    }

    private static UsageSnapshot Snapshot() => new(string.Empty, string.Empty, string.Empty, 100, Now, UsageStatus.Available);
}
