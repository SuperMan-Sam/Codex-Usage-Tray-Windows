using System.Diagnostics;
using System.Text.Json;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.TokenMeter;

if (args.Contains("--quota"))
{
    Stopwatch watch = Stopwatch.StartNew();
    var snapshot = await new CodexAppServerReader().ReadAsync();
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        snapshot.Source, snapshot.Status, snapshot.RefreshError, snapshot.CapturedAt,
        snapshot.FiveHourLimit, snapshot.WeeklyLimit, snapshot.Buckets, snapshot.AccountLifetimeTokens,
        ElapsedMilliseconds = watch.ElapsedMilliseconds,
    }, new JsonSerializerOptions { WriteIndented = true }));
    return snapshot.HasLimits ? 0 : 2;
}

string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexUsageTray", "Pricing");
if (args.Contains("--scan"))
{
    TokenUsageScanner scanner = new();
    for (int pass = 1; pass <= 2; pass++)
    {
        var scan = await scanner.ScanAsync(cacheDirectory: cache);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Pass = pass, scan.ScannedFileCount, scan.CachedFileCount, scan.IncrementalFileCount, scan.FailedFileCount,
            scan.BytesRead, scan.ElapsedMilliseconds, scan.WorkingSetBytes,
            Entries = scan.Entries.Count, Tokens = scan.Entries.Sum(entry => entry.Tokens.Total),
            scan.WeeklyQuotaHistory.TotalUsedPercent, scan.WeeklyQuotaHistory.CycleCount,
        }));
    }
    return 0;
}
Console.WriteLine("TrayDiagnostics --quota | --scan");
return 0;
