using System.Net;
using System.Text;
using System.Text.Json;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services.TokenMeter;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class TokenPricingServiceTests
{
    [TestMethod]
    public void PricingDataset_RepeatedModelLookup_RecalculatesCostForEachTokenCount()
    {
        TokenPricingDataset dataset = new(new Dictionary<string, TokenModelPricing>
        {
            ["gpt-test"] = new() { InputCostPerToken = 0.000001m },
        }, null, DateTimeOffset.Now, false, "test");

        Assert.AreEqual(0.000010m, dataset.Calculate("gpt-test", "openai", new TokenBreakdown(10, 0, 0, 0, 0))?.Cost);
        Assert.AreEqual(0.000020m, dataset.Calculate("gpt-test", "openai", new TokenBreakdown(20, 0, 0, 0, 0))?.Cost);
        Assert.IsNull(dataset.Calculate("unlisted-model", "openai", new TokenBreakdown(10, 0, 0, 0, 0)));
        Assert.IsNull(dataset.Calculate("unlisted-model", "openai", new TokenBreakdown(20, 0, 0, 0, 0)));
    }

    [TestMethod]
    public void PricingDataset_OneHourCacheWrites_UseTwiceTheInputRateUnlessListed()
    {
        TokenPricingDataset dataset = new(new Dictionary<string, TokenModelPricing>
        {
            ["claude-test"] = new() { InputCostPerToken = 0.000005m, CacheCreationInputTokenCost = 0.00000625m },
            ["claude-listed"] = new() { InputCostPerToken = 0.000005m, CacheCreationInputTokenCost = 0.00000625m, CacheCreationInputTokenCostAbove1Hr = 0.000009m },
        }, null, DateTimeOffset.Now, false, "test");
        TokenBreakdown tokens = new(0, 0, 0, 1000, 0);

        Assert.AreEqual(0.00625m, dataset.Calculate("claude-test", "anthropic", tokens)?.Cost, "5-minute writes");
        Assert.AreEqual(0.01m, dataset.Calculate("claude-test", "anthropic", tokens, cacheWrite1h: 1000)?.Cost, "1-hour writes at 2x input");
        Assert.AreEqual(0.003125m + 0.005m, dataset.Calculate("claude-test", "anthropic", tokens, cacheWrite1h: 500)?.Cost, "mixed");
        Assert.AreEqual(0.009m, dataset.Calculate("claude-listed", "anthropic", tokens, cacheWrite1h: 1000)?.Cost, "listed 1-hour rate wins");
    }

    [TestMethod]
    public async Task GetPricingAsync_WhenCacheIsFresh_DoesNotRenewItsTimestamp()
    {
        using TempCache cache = new();
        long timestamp = DateTimeOffset.Now.AddMinutes(-30).ToUnixTimeSeconds();
        string json = JsonSerializer.Serialize(new { timestamp, data = new Dictionary<string, TokenModelPricing>() });
        foreach (string file in new[] { "pricing-litellm.json", "pricing-openrouter.json" })
        {
            File.WriteAllText(Path.Combine(cache.Path, file), json);
        }

        using HttpClient client = new(new StaticPricingHandler(true));
        using TokenPricingService service = new(client);
        TokenPricingDataset result = await service.GetPricingAsync(cache.Path);

        Assert.IsFalse(result.Snapshot.UsedStaleCache);
        Assert.AreEqual(json, File.ReadAllText(Path.Combine(cache.Path, "pricing-litellm.json")));
        Assert.AreEqual(json, File.ReadAllText(Path.Combine(cache.Path, "pricing-openrouter.json")));
    }

    [TestMethod]
    public async Task GetPricingAsync_WhenCacheTimestampIsInvalid_RefreshesOnline()
    {
        using TempCache cache = new();
        File.WriteAllText(Path.Combine(cache.Path, "pricing-litellm.json"), "{\"timestamp\":9223372036854775807,\"data\":{}}");
        using HttpClient client = new(new StaticPricingHandler(false));
        using TokenPricingService service = new(client);

        TokenPricingDataset result = await service.GetPricingAsync(cache.Path);

        Assert.AreEqual(1, result.Snapshot.LiteLlmModelCount);
    }

    [TestMethod]
    public async Task GetPricingAsync_WhenCacheWriteFails_KeepsOnlinePricing()
    {
        using TempCache cache = new();
        Directory.CreateDirectory(Path.Combine(cache.Path, "pricing-litellm.json"));
        using HttpClient client = new(new StaticPricingHandler(false));
        using TokenPricingService service = new(client);

        TokenPricingDataset result = await service.GetPricingAsync(cache.Path);

        Assert.AreEqual(1, result.Snapshot.LiteLlmModelCount);
        Assert.IsFalse(result.Snapshot.UsedStaleCache);
        Assert.IsEmpty(Directory.GetFiles(cache.Path, "*.tmp"));
    }

    [TestMethod]
    public void PricingDataset_CalculatesTieredCost()
    {
        TokenPricingDataset dataset = new(new Dictionary<string, TokenModelPricing>
        {
            ["gpt-test"] = new()
            {
                InputCostPerToken = 0.000001m,
                InputCostPerTokenAbove200KTokens = 0.000002m,
                OutputCostPerToken = 0.000003m,
                CacheReadInputTokenCost = 0.0000001m,
            },
        }, null, DateTimeOffset.Now, false, "test");

        TokenCostEstimate? estimate = dataset.Calculate(
            "gpt-test",
            "openai",
            new TokenBreakdown(250_000, 10_000, 50_000, 0, 0));

        Assert.IsNotNull(estimate);
        Assert.AreEqual(0.335000m, estimate.Cost);
    }

    [TestMethod]
    public void PricingDataset_WhenUnknownModel_ReturnsNull()
    {
        TokenPricingDataset dataset = new([], [], DateTimeOffset.Now, false, "test");

        TokenCostEstimate? estimate = dataset.Calculate("missing-model", "openai", new TokenBreakdown(1, 0, 0, 0, 0));

        Assert.IsNull(estimate);
    }

    [TestMethod]
    public void PricingDataset_WhenLiteLlmHasCaseDuplicate_DoesNotThrow()
    {
        TokenPricingDataset dataset = new(new Dictionary<string, TokenModelPricing>
        {
            ["together_ai/BAAI/bge-base-en-v1.5"] = new() { InputCostPerToken = 0.000001m },
            ["together_ai/baai/bge-base-en-v1.5"] = new() { InputCostPerToken = 0.000002m },
        }, null, DateTimeOffset.Now, false, "test");

        Assert.AreEqual(1, dataset.Snapshot.LiteLlmModelCount);
    }

    [TestMethod]
    public async Task GetPricingAsync_FetchesOnlineAndCaches()
    {
        using TempCache cache = new();
        using HttpClient client = new(new StaticPricingHandler(false));
        TokenPricingService service = new(client);

        TokenPricingDataset dataset = await service.GetPricingAsync(cache.Path);

        Assert.AreEqual(1, dataset.Snapshot.LiteLlmModelCount);
        Assert.AreEqual(1, dataset.Snapshot.OpenRouterModelCount);
        Assert.IsFalse(dataset.Snapshot.UsedStaleCache);
        Assert.IsTrue(File.Exists(System.IO.Path.Combine(cache.Path, "pricing-litellm.json")));
        Assert.IsTrue(File.Exists(System.IO.Path.Combine(cache.Path, "pricing-openrouter.json")));
    }

    [TestMethod]
    public async Task GetPricingAsync_WhenOnlineFails_UsesStaleCache()
    {
        using TempCache cache = new();
        cache.WriteStaleCaches();
        using HttpClient client = new(new StaticPricingHandler(true));
        TokenPricingService service = new(client);

        TokenPricingDataset dataset = await service.GetPricingAsync(cache.Path);

        Assert.IsTrue(dataset.Snapshot.UsedStaleCache);
        Assert.AreEqual(1, dataset.Snapshot.LiteLlmModelCount);
        Assert.AreEqual(1, dataset.Snapshot.OpenRouterModelCount);
    }

    private sealed class StaticPricingHandler(bool fail) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (fail)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            string body = request.RequestUri?.Host.Contains("openrouter", StringComparison.OrdinalIgnoreCase) == true
                ? """{"data":[{"id":"openai/gpt-router","pricing":{"prompt":"0.000003","completion":"0.000004"}}]}"""
                : """{"gpt-test":{"input_cost_per_token":0.000001,"output_cost_per_token":0.000002}}""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class TempCache : IDisposable
    {
        public TempCache()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CodexUsageTrayPricingTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void WriteStaleCaches()
        {
            long staleTimestamp = DateTimeOffset.Now.AddDays(-2).ToUnixTimeSeconds();
            File.WriteAllText(
                System.IO.Path.Combine(Path, "pricing-litellm.json"),
                $"{{\"timestamp\":{staleTimestamp},\"data\":{{\"gpt-stale\":{{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002}}}}}}");
            File.WriteAllText(
                System.IO.Path.Combine(Path, "pricing-openrouter.json"),
                $"{{\"timestamp\":{staleTimestamp},\"data\":{{\"openai/gpt-router\":{{\"input_cost_per_token\":0.000003,\"output_cost_per_token\":0.000004}}}}}}");
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
