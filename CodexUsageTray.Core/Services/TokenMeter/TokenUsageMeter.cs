using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

public sealed class TokenUsageMeter
{
    private readonly TokenUsageScanner _scanner;
    private readonly TokenPricingService _pricingService;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public TokenUsageMeter()
        : this(new TokenUsageScanner(), new TokenPricingService())
    {
    }

    public TokenUsageMeter(TokenUsageScanner scanner, TokenPricingService pricingService)
    {
        _scanner = scanner;
        _pricingService = pricingService;
    }

    // Entries keep their identity between scans, so prices are only computed for new entries
    // or after the pricing data changes. Only touched from inside the refresh gate.
    private Dictionary<TokenUsageEntry, TokenUsageEntry> _priced = new(ReferenceEqualityComparer.Instance);
    private TokenPricingDataset? _pricedWith;

    private IReadOnlyList<TokenUsageEntry>? _lastPricingInput;
    private List<TokenUsageEntry>? _lastPricingOutput;
    private TokenUsageAggregator.PreparedUsage? _prepared;

    /// <summary>Waits for any background cache write, e.g. before the app exits.</summary>
    public Task FlushAsync() => _scanner.FlushAsync();

    private List<TokenUsageEntry> PriceEntries(IReadOnlyList<TokenUsageEntry> entries, TokenPricingDataset? pricing, CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(pricing, _pricedWith))
        {
            _priced = new(ReferenceEqualityComparer.Instance);
            _pricedWith = pricing;
            _lastPricingInput = null;
        }

        // Unchanged scan: hand back the same priced list so the aggregation can be reused too.
        if (ReferenceEquals(entries, _lastPricingInput) && _lastPricingOutput is not null)
        {
            return _lastPricingOutput;
        }

        TokenUsageEntry[] result = new TokenUsageEntry[entries.Count];
        List<int> missing = [];
        for (int index = 0; index < entries.Count; index++)
        {
            TokenUsageEntry entry = entries[index];
            if (entry.Cost is not null || pricing is null)
            {
                result[index] = entry;
            }
            else if (_priced.TryGetValue(entry, out TokenUsageEntry? pricedEntry))
            {
                result[index] = pricedEntry;
            }
            else
            {
                missing.Add(index);
            }
        }

        // The first refresh prices every entry; spread that across cores.
        if (pricing is not null && missing.Count > 0)
        {
            Parallel.ForEach(missing, new ParallelOptions { CancellationToken = cancellationToken }, index =>
            {
                TokenUsageEntry entry = entries[index];
                TokenCostEstimate? estimate = pricing.Calculate(entry.Model, entry.Provider, entry.Tokens, entry.CacheWrite1h);
                result[index] = estimate is null ? entry : entry with { Cost = estimate.Cost, CostSource = estimate.Source };
            });
        }

        Dictionary<TokenUsageEntry, TokenUsageEntry> priced = new(entries.Count, ReferenceEqualityComparer.Instance);
        for (int index = 0; index < entries.Count; index++)
        {
            if (entries[index].Cost is null && pricing is not null)
            {
                priced[entries[index]] = result[index];
            }
        }

        _priced = priced;
        _lastPricingInput = entries;
        _lastPricingOutput = [.. result];
        return _lastPricingOutput;
    }

    public async Task<TokenUsageSnapshot> RefreshAsync(
        TokenUsageRange range,
        string cacheDirectory,
        TokenUsageWindow? fiveHourWindow = null,
        TokenUsageWindow? weeklyWindow = null,
        TokenUsageScanOptions? scanOptions = null,
        CancellationToken cancellationToken = default,
        TokenUsageFilter? filter = null)
    {
        if (!await _refreshGate.WaitAsync(0, cancellationToken))
        {
            return TokenUsageSnapshot.Empty(DateTimeOffset.Now, range, "Token refresh already in progress");
        }

        try
        {
            TokenUsageScanResult scanResult = await _scanner.ScanAsync(scanOptions, cancellationToken, cacheDirectory).ConfigureAwait(false);
            TokenPricingDataset? pricing = null;
            try
            {
                pricing = await _pricingService.GetPricingAsync(cacheDirectory, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException
                or System.Text.Json.JsonException
                or HttpRequestException
                or InvalidOperationException
                or ArgumentException)
            {
                pricing = null;
            }

            List<TokenUsageEntry> pricedEntries = PriceEntries(scanResult.Entries, pricing, cancellationToken);

            DateTimeOffset now = DateTimeOffset.Now;
            if (_prepared is null || !_prepared.CanReuse(pricedEntries, range, now, filter))
            {
                _prepared = TokenUsageAggregator.Prepare(pricedEntries, range, now, filter);
            }

            return TokenUsageAggregator.Complete(
                _prepared,
                now,
                pricing?.Snapshot,
                scanResult.ScannedFileCount,
                scanResult.FailedFileCount,
                fiveHourWindow,
                weeklyWindow) with
                {
                    WeeklyQuotaHistory = scanResult.WeeklyQuotaHistory,
                    ScanElapsedMilliseconds = scanResult.ElapsedMilliseconds,
                    ScanBytesRead = scanResult.BytesRead,
                    ScanWorkingSetBytes = scanResult.WorkingSetBytes,
                    CachedFileCount = scanResult.CachedFileCount,
                    IncrementalFileCount = scanResult.IncrementalFileCount,
                };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or HttpRequestException or TaskCanceledException)
        {
            return TokenUsageSnapshot.Empty(DateTimeOffset.Now, range, $"Token usage unavailable: {ex.Message}");
        }
        finally
        {
            _refreshGate.Release();
        }
    }
}
