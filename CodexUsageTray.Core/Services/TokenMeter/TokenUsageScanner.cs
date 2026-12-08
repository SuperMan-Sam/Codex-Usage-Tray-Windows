using CodexUsageTray.Core.Models;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CodexUsageTray.Core.Services.TokenMeter;

public sealed partial class TokenUsageScanner
{
    private readonly TokenUsageFileParser _parser;
    private readonly CodexServiceTierReader _serviceTierReader = new();
    private readonly Dictionary<string, CachedFile> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private string? _loadedCacheDirectory;
    private Task _pendingSave = Task.CompletedTask;
    private List<TokenUsageEntry>? _lastEntries;
    private const int CacheVersion = 7;
    private const string CacheFileName = "token-scan-v7.bin.gz";
    private static readonly TimeSpan StaleCacheAge = TimeSpan.FromDays(7);
    private const long LargeRebuildBytes = 256L * 1024 * 1024;

    public TokenUsageScanner()
        : this(new TokenUsageFileParser())
    {
    }

    public TokenUsageScanner(TokenUsageFileParser parser)
    {
        _parser = parser;
    }

    public async Task<TokenUsageScanResult> ScanAsync(TokenUsageScanOptions? options = null, CancellationToken cancellationToken = default, string? cacheDirectory = null)
    {
        options ??= new TokenUsageScanOptions();
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Scan(options, cancellationToken, cacheDirectory), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private TokenUsageScanResult Scan(TokenUsageScanOptions options, CancellationToken cancellationToken, string? cacheDirectory)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        long bytesRead = 0;
        int incrementalFiles = 0;
        bool dirty = LoadCache(cacheDirectory);
        bool contentChanged = dirty;
        List<TokenUsageEntry> entries = [];
        List<WeeklyQuotaSample> weeklyQuotaSamples = [];
        int scannedFiles = 0;
        int failedFiles = 0;
        int cachedFiles = 0;
        HashSet<string> visitedFiles = new(StringComparer.OrdinalIgnoreCase);

        // Phase 1: enumerate and fingerprint (cheap, sequential).
        List<ScanItem> items = [];
        foreach (TokenClientDefinition client in TokenClientCatalog.All)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int parserVersion = TokenUsageFileParser.ParserVersion(client.Id);
            foreach (string path in EnumerateClientFiles(client, options, () => failedFiles++, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                scannedFiles++;
                string cacheKey = client.Id + "\n" + path;
                visitedFiles.Add(cacheKey);

                TokenFileFingerprint fingerprint;
                try
                {
                    fingerprint = TokenFileFingerprint.FromFile(new FileInfo(path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failedFiles++;
                    continue;
                }

                _cache.TryGetValue(cacheKey, out CachedFile? cached);
                if (cached is not null && cached.ParserVersion != parserVersion)
                {
                    // Written by an older parser for this client: reparse from scratch.
                    cached = null;
                }

                items.Add(new ScanItem(client, path, cacheKey, fingerprint, cached, parserVersion,
                    NeedsParse: cached is null || cached.Fingerprint != fingerprint));
            }
        }

        // Phase 2: parse changed files in parallel; a full rebuild reads gigabytes of logs.
        ScanItem[] toParse = items.Where(item => item.NeedsParse).ToArray();
        TokenFileParseResult[] parsed = new TokenFileParseResult[toParse.Length];
        Parallel.For(0, toParse.Length, new ParallelOptions
        {
            CancellationToken = cancellationToken,
            // Bounded: each worker can hold a large log in memory.
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
        }, index =>
        {
            ScanItem item = toParse[index];
            parsed[index] = item.Client.Id == "codex"
                ? _parser.ParseCodexIncrement(item.Client, item.Path, item.Cached?.Checkpoint)
                : _parser.ParseFile(item.Client, item.Path);
        });

        // Phase 3: merge in enumeration order so results are deterministic.
        int parsedIndex = 0;
        foreach (ScanItem item in items)
        {
            if (!item.NeedsParse)
            {
                cachedFiles++;
                entries.AddRange(item.Cached!.Entries);
                weeklyQuotaSamples.AddRange(item.Cached.WeeklyQuotaSamples);
                continue;
            }

            TokenFileParseResult result = parsed[parsedIndex++];
            CachedFile? cached = item.Cached;
            bytesRead += item.Client.Id == "codex" ? result.BytesRead : item.Fingerprint.Length;
            if (result.Resumed && cached is not null)
            {
                incrementalFiles++;
                result = result with
                {
                    Entries = cached.Entries.Concat(result.Entries).ToArray(),
                    WeeklyQuotaSamples = cached.WeeklyQuotaSamples.Concat(result.WeeklyQuotaSamples)
                        .GroupBy(sample => sample.ResetsAt)
                        .Select(group => new WeeklyQuotaSample(group.Key, group.Max(sample => sample.UsedPercent),
                            group.Min(sample => sample.FirstObservedAt), group.Max(sample => sample.LastObservedAt))).ToArray(),
                };
            }

            dirty = true;
            if (_cache.Remove(item.CacheKey) || result.Entries.Count > 0 || result.WeeklyQuotaSamples.Count > 0)
            {
                contentChanged = true;
            }

            if (result.Succeeded)
            {
                try
                {
                    // Do not persist a snapshot taken while the source was changing.
                    if (item.Fingerprint == TokenFileFingerprint.FromFile(new FileInfo(item.Path)))
                    {
                        _cache[item.CacheKey] = new CachedFile(item.Fingerprint, result.Entries)
                        {
                            WeeklyQuotaSamples = result.WeeklyQuotaSamples,
                            Checkpoint = result.Checkpoint,
                            ParserVersion = item.ParserVersion,
                        };
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            entries.AddRange(result.Entries);
            weeklyQuotaSamples.AddRange(result.WeeklyQuotaSamples);
            if (!result.Succeeded)
            {
                failedFiles++;
            }
        }

        foreach (string removedPath in _cache.Keys.Where(path => !visitedFiles.Contains(path)).ToArray())
        {
            _cache.Remove(removedPath);
            dirty = true;
            contentChanged = true;
        }

        // Hand back the previous list when nothing changed so downstream stages can reuse their results.
        if (!contentChanged && _lastEntries is not null && _lastEntries.Count == entries.Count)
        {
            entries = _lastEntries;
        }

        _lastEntries = entries;

        // A rebuild streams gigabytes through parsers in parallel; give that memory back once instead of
        // leaving a tray app sitting on a 2 GB working set.
        if (bytesRead > LargeRebuildBytes)
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (dirty && cacheDirectory is not null)
        {
            // Persisting is only for the next launch; don't make this refresh wait for it.
            Dictionary<string, CachedFile> snapshot = new(_cache, StringComparer.OrdinalIgnoreCase);
            Task previous = _pendingSave;
            _pendingSave = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                SaveCache(cacheDirectory, snapshot);
            });
        }

        TokenClientDefinition codex = TokenClientCatalog.All.First(client => client.Id == "codex");
        string modeDatabase = Path.Combine(options.ResolveRoot(codex), "logs_2.sqlite");
        IReadOnlyList<TokenUsageEntry> classifiedEntries = _serviceTierReader.Apply(entries, modeDatabase, cancellationToken);
        return new TokenUsageScanResult(classifiedEntries, scannedFiles, failedFiles)
        {
            CachedFileCount = cachedFiles,
            WeeklyQuotaHistory = WeeklyQuotaHistoryAggregator.Build(weeklyQuotaSamples),
            BytesRead = bytesRead,
            IncrementalFileCount = incrementalFiles,
            ElapsedMilliseconds = elapsed.ElapsedMilliseconds,
            WorkingSetBytes = Environment.WorkingSet,
        };
    }

    private bool LoadCache(string? directory)
    {
        if (directory is null || string.Equals(directory, _loadedCacheDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _loadedCacheDirectory = directory;
        try
        {
            Dictionary<string, CachedFile>? files = ReadCacheFile(Path.Combine(directory, CacheFileName));
            if (files is null)
            {
                return true;
            }

            foreach (var pair in files)
            {
                _cache.TryAdd(pair.Key, pair.Value);
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            // EndOfStreamException is an IOException: a truncated cache is rebuilt from source.
            return true;
        }
    }

    /// <summary>Waits for a cache write started by an earlier scan (used before exit and by tests).</summary>
    public Task FlushAsync() => _pendingSave;

    private static void SaveCache(string directory, Dictionary<string, CachedFile> files)
    {
        string tempPath = Path.Combine(directory, CacheFileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(directory);
            using (FileStream file = File.Create(tempPath))
            {
                WriteCacheFile(file, files);
            }
            File.Move(tempPath, Path.Combine(directory, CacheFileName), overwrite: true);
            DeleteStaleCaches(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Token scan cache could not be saved: {0}", ex.Message);
        }
        finally
        {
            try { File.Delete(tempPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // Earlier cache formats are never read again. Leave recently written ones alone in case an
    // older build of the app is still running and rewriting its own file.
    private static void DeleteStaleCaches(string directory)
    {
        foreach (string path in Directory.EnumerateFiles(directory, "token-scan-v*.gz"))
        {
            Match match = StaleCacheName().Match(Path.GetFileName(path));
            if (!match.Success || int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= CacheVersion)
            {
                continue;
            }

            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > StaleCacheAge)
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [GeneratedRegex(@"^token-scan-v(\d{1,4})\.(json|bin)\.gz$", RegexOptions.IgnoreCase)]
    private static partial Regex StaleCacheName();

    private static IEnumerable<string> EnumerateClientFiles(TokenClientDefinition client, TokenUsageScanOptions options, Action onFailure, CancellationToken cancellationToken)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string configuredPath in options.ResolveClientDirectories(client))
        {
            foreach (string path in EnumerateConfiguredPath(client, configuredPath, onFailure, cancellationToken))
            {
                if (seen.Add(path))
                {
                    yield return path;
                }
            }
        }
    }

    private static IEnumerable<string> EnumerateConfiguredPath(TokenClientDefinition client, string configuredPath, Action onFailure, CancellationToken cancellationToken)
    {
        if (File.Exists(configuredPath))
        {
            if (FileMatches(configuredPath, client.Pattern))
            {
                yield return configuredPath;
            }

            yield break;
        }

        if (!Directory.Exists(configuredPath))
        {
            yield break;
        }

        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(configuredPath);
        EnumerationOptions enumerationOptions = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchType = MatchType.Simple,
        };
        while (pendingDirectories.TryPop(out string? directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, client.Pattern, enumerationOptions);
                foreach (string child in Directory.GetDirectories(directory, "*", enumerationOptions))
                {
                    pendingDirectories.Push(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onFailure();
                continue;
            }

            foreach (string file in files)
            {
                yield return file;
            }
        }
    }

    private static bool FileMatches(string path, string pattern)
    {
        string fileName = Path.GetFileName(path);
        if (string.Equals(pattern, fileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (pattern.StartsWith('*') && fileName.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (pattern.EndsWith('*') && fileName.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (pattern.Contains('*', StringComparison.Ordinal))
        {
            string[] parts = pattern.Split('*', StringSplitOptions.RemoveEmptyEntries);
            int index = 0;
            foreach (string part in parts)
            {
                int found = fileName.IndexOf(part, index, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    return false;
                }

                index = found + part.Length;
            }

            return true;
        }

        return false;
    }

    private sealed record CachedFile(TokenFileFingerprint Fingerprint, IReadOnlyList<TokenUsageEntry> Entries)
    {
        public IReadOnlyList<WeeklyQuotaSample> WeeklyQuotaSamples { get; init; } = Array.Empty<WeeklyQuotaSample>();
        public CodexParseCheckpoint? Checkpoint { get; init; }
        public int ParserVersion { get; init; }
    }

    private sealed record ScanItem(TokenClientDefinition Client, string Path, string CacheKey, TokenFileFingerprint Fingerprint,
        CachedFile? Cached, int ParserVersion, bool NeedsParse);
}
