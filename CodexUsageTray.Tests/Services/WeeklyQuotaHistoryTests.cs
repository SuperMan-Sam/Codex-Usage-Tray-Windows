using System.Text.Json;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services.TokenMeter;
using CodexUsageTray.ViewModels;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class WeeklyQuotaHistoryTests
{
    private static readonly DateTimeOffset Observed = DateTimeOffset.Parse("2026-09-15T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly long Reset = Observed.AddDays(5).ToUnixTimeSeconds();

    [TestMethod]
    public void Build_RepeatedSnapshotsAcrossFiles_SumsCyclePeaksInsteadOfObservations()
    {
        WeeklyQuotaSample sample = new(Reset, 20, Observed, Observed);
        WeeklyQuotaHistory result = WeeklyQuotaHistoryAggregator.Build(
            [sample, sample with { UsedPercent = 75 }, sample with { UsedPercent = 30 },
             sample with { UsedPercent = 75 }, sample with { ResetsAt = Reset + 604800, UsedPercent = 80 },
             sample with { ResetsAt = Reset + 1209600, UsedPercent = 100 }]);

        Assert.AreEqual(255m, result.TotalUsedPercent);
        Assert.AreEqual(2.55m, result.EquivalentWeeks);
        Assert.AreEqual(3, result.CycleCount);
    }

    [TestMethod]
    public void Build_NeighboringResetSeconds_DeduplicatesWithoutMergingNewCycles()
    {
        WeeklyQuotaSample sample = new(Reset, 30, Observed, Observed);
        WeeklyQuotaHistory result = WeeklyQuotaHistoryAggregator.Build(
            [sample with { ResetsAt = Reset + 30, UsedPercent = 50 }, sample,
             sample with { ResetsAt = Reset + 1, UsedPercent = 40 },
             sample with { ResetsAt = Reset + 3600, UsedPercent = 10 }]);

        Assert.AreEqual(60m, result.TotalUsedPercent);
        Assert.AreEqual(2, result.CycleCount);
    }

    [TestMethod]
    public void Build_ResetDriftFormsChain_AnchorsToleranceToFirstReset()
    {
        WeeklyQuotaSample sample = new(Reset, 20, Observed, Observed);
        WeeklyQuotaHistory result = WeeklyQuotaHistoryAggregator.Build(
            [sample, sample with { ResetsAt = Reset + 50, UsedPercent = 30 },
             sample with { ResetsAt = Reset + 100, UsedPercent = 40 }]);
        Assert.AreEqual(70m, result.TotalUsedPercent);
        Assert.AreEqual(2, result.CycleCount);
    }

    [TestMethod]
    public void Build_EmptyAndZeroUsage_DistinguishesMissingHistoryFromUnusedQuota()
    {
        Assert.IsFalse(WeeklyQuotaHistoryAggregator.Build([]).HasData);
        WeeklyQuotaHistory zero = WeeklyQuotaHistoryAggregator.Build([new(Reset, 0, Observed, Observed)]);
        Assert.IsTrue(zero.HasData);
        Assert.AreEqual(0m, zero.TotalUsedPercent);
        Assert.AreEqual(1, zero.CycleCount);
    }

    [TestMethod]
    public void ParseFile_QuotaOnlyAndDuplicateTokenEvents_KeepsLatestCyclePeak()
    {
        using Fixture fixture = new();
        string path = fixture.Write("quota.jsonl", Row(20), Row(60), Row(60), Row(40));
        TokenFileParseResult result = Parse(path);

        Assert.IsTrue(result.Succeeded);
        Assert.IsEmpty(result.Entries);
        Assert.HasCount(1, result.WeeklyQuotaSamples);
        Assert.AreEqual(60m, result.WeeklyQuotaSamples[0].UsedPercent);
    }

    [TestMethod]
    public void ParseFile_WeeklyPrimaryOrSecondaryAndLegacyLimit_RecognizesSharedWeeklyQuota()
    {
        using Fixture fixture = new();
        string path = fixture.Write("quota.jsonl", Row(20), Row(60, slot: "secondary", limitId: null), Row(80, duration: 300));
        WeeklyQuotaHistory history = WeeklyQuotaHistoryAggregator.Build(Parse(path).WeeklyQuotaSamples);

        Assert.AreEqual(60m, history.TotalUsedPercent);
        Assert.AreEqual(1, history.CycleCount);
    }

    [TestMethod]
    public void ParseFile_ModelSpecificInvalidAndQuotedUsage_DoesNotInflateHistory()
    {
        using Fixture fixture = new();
        string path = fixture.Write("quota.jsonl", Row(20),
            Row(90, limitId: "codex_other_model"), Row(101), Row(-1), Row(90, reset: Reset + 604800),
            Row(90, reset: Observed.ToUnixTimeSeconds() - 60),
            JsonSerializer.Serialize(new { type = "response_item", payload = new { text = Row(100) } }), "{bad json");

        Assert.AreEqual(20m, WeeklyQuotaHistoryAggregator.Build(Parse(path).WeeklyQuotaSamples).TotalUsedPercent);
    }

    private static async Task<TokenUsageScanResult> ScanAndFlushAsync(Fixture fixture)
    {
        TokenUsageScanner scanner = new();
        TokenUsageScanResult result = await scanner.ScanAsync(fixture.Options, cacheDirectory: fixture.Cache);
        await scanner.FlushAsync();
        return result;
    }

    [TestMethod]
    public async Task ScanAsync_RestartAndAppendedQuotaOnlyEvent_UsesCacheAndUpdatesHistory()
    {
        using Fixture fixture = new();
        string path = fixture.Write("quota.jsonl", Row(20));
        // Another session sees the same account-wide percentage; it must not add 20% again.
        fixture.Write("another-session.jsonl", Row(20));
        TokenUsageScanResult first = await ScanAndFlushAsync(fixture);
        TokenUsageScanResult restarted = await ScanAndFlushAsync(fixture);
        Assert.AreEqual(20m, first.WeeklyQuotaHistory.TotalUsedPercent);
        Assert.AreEqual(first.WeeklyQuotaHistory.TotalUsedPercent, restarted.WeeklyQuotaHistory.TotalUsedPercent);
        CollectionAssert.AreEqual(first.WeeklyQuotaHistory.Cycles.ToArray(), restarted.WeeklyQuotaHistory.Cycles.ToArray());
        Assert.AreEqual(2, restarted.CachedFileCount);

        File.AppendAllText(path, Row(55) + Environment.NewLine);
        TokenUsageScanResult changed = await ScanAndFlushAsync(fixture);
        Assert.AreEqual(55m, changed.WeeklyQuotaHistory.TotalUsedPercent);
        Assert.AreEqual(1, changed.WeeklyQuotaHistory.CycleCount);
    }

    [TestMethod]
    public void ApplyTokenSnapshot_WeeklyHistory_NotifiesAndShowsTotalAboveOneHundredPercent()
    {
        MainViewModel viewModel = new();
        List<string?> notifications = [];
        viewModel.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        WeeklyQuotaHistory history = new(255, 3, Observed, Observed.AddDays(7));
        TokenUsageSnapshot snapshot = TokenUsageSnapshot.Empty(Observed, TokenUsageRange.Today) with { WeeklyQuotaHistory = history };
        viewModel.ApplyTokenSnapshot(snapshot);

        Assert.AreEqual(AppText.FormatWeeklyQuotaTotal(history), viewModel.WeeklyQuotaTotalText);
        Assert.AreEqual(AppText.FormatWeeklyQuotaDetail(history), viewModel.WeeklyQuotaDetailText);
        CollectionAssert.Contains(notifications, nameof(MainViewModel.WeeklyQuotaTotalText));
        CollectionAssert.Contains(notifications, nameof(MainViewModel.WeeklyQuotaDetailText));
        viewModel.ApplyTokenSnapshot(snapshot with { Range = TokenUsageRange.AllHistory });
        Assert.AreEqual(AppText.FormatWeeklyQuotaTotal(history), viewModel.WeeklyQuotaTotalText);
    }

    private static TokenFileParseResult Parse(string path) =>
        new TokenUsageFileParser().ParseFile(TokenClientCatalog.All.First(client => client.Id == "codex"), path);

    private static string Row(decimal percent, string slot = "primary", string? limitId = "codex", int duration = 10080, long? reset = null)
    {
        Dictionary<string, object?> limits = new()
        {
            ["limit_id"] = limitId,
            [slot] = new { used_percent = percent, window_minutes = duration, resets_at = reset ?? Reset },
        };
        return JsonSerializer.Serialize(new { timestamp = Observed, type = "event_msg", payload = new { type = "token_count", info = (object?)null, rate_limits = limits } });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "CodexWeeklyQuotaTests", Guid.NewGuid().ToString("N"));
        public string Cache => Path.Combine(_root, "cache");
        public TokenUsageScanOptions Options => new()
        {
            HomeDirectory = _root, XdgDataDirectory = _root, ConfigDirectory = _root,
            EnvironmentOverrides = new(StringComparer.OrdinalIgnoreCase)
            { ["CODEX_HOME"] = _root, ["HERMES_HOME"] = _root, ["CODEBUFF_DATA_DIR"] = _root },
        };

        public string Write(string name, params string[] rows)
        {
            string directory = Path.Combine(_root, "sessions");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, name);
            File.WriteAllLines(path, rows);
            return path;
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
