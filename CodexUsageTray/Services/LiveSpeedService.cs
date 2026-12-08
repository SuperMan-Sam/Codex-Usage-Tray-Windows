using System.Collections.Concurrent;
using System.Text;
using CodexUsageTray.Core.Services.LiveSpeed;
using CodexUsageTray.Core.Services.TokenMeter;
using Microsoft.UI.Dispatching;

namespace CodexUsageTray.Services;

/// <summary>
/// Follows the Codex and Claude session logs as they are written and reports the current output speed. Only the bytes
/// appended since the last look are read, once a second, from files that changed recently.
/// </summary>
internal sealed class LiveSpeedService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FollowFor = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ClaudeQuiet = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SpeedStaleAfter = TimeSpan.FromMinutes(3);
    private const int SeedBytes = 256 * 1024;

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly IReadOnlyList<(string Client, string Directory)> _roots;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, string> _touched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FollowedFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly OutputSpeedMeter _meter = new();
    private readonly Timer _timer;
    private int _ticking;
    private volatile bool _rescan = true;
    private bool _disposed;
    private IReadOnlyList<LiveOutputSpeed> _reported = [];

    public LiveSpeedService(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue;
        TokenUsageScanOptions options = new();
        _roots = new[] { "codex", "claude" }
            .Select(client => (client, options.ResolveClientDirectory(TokenClientCatalog.All.First(item => item.Id == client))))
            .ToList();
        foreach ((string client, string directory) in _roots)
        {
            Watch(client, directory);
        }

        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, PollInterval);
    }

    /// <summary>Raised on the UI thread with one speed per client that answered in the last few minutes (possibly none).</summary>
    public event EventHandler<IReadOnlyList<LiveOutputSpeed>>? SpeedChanged;

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.Dispose();
        }
    }

    private void Watch(string client, string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            FileSystemWatcher watcher = new(directory, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, args) => _touched[args.FullPath] = client;
            watcher.Changed += (_, args) => _touched[args.FullPath] = client;
            watcher.Renamed += (_, args) => _touched[args.FullPath] = client;
            watcher.Error += (_, _) => _rescan = true;
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Live speed watcher failed: {0}", ex.GetType().Name);
        }
    }

    private void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _ticking, 1) == 1)
        {
            return;
        }

        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (_rescan)
            {
                _rescan = false;
                Discover(now);
            }

            foreach (string path in _touched.Keys)
            {
                if (_touched.TryRemove(path, out string? client) && !_files.ContainsKey(path))
                {
                    _files[path] = new FollowedFile(path, client, now);
                }
            }

            foreach (FollowedFile file in _files.Values.ToList())
            {
                foreach (ResponseSpeed speed in file.ReadAppended(now))
                {
                    _meter.Add(speed);
                }

                if (file.Tracker.Flush(now, ClaudeQuiet) is { } finished)
                {
                    _meter.Add(finished);
                }

                if (now - file.LastGrowth > FollowFor)
                {
                    _files.Remove(file.Path);
                }
            }

            Report(_meter.Current(now, SpeedWindow, SpeedStaleAfter));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Live speed poll failed: {0}", ex.GetType().Name);
        }
        finally
        {
            Volatile.Write(ref _ticking, 0);
        }
    }

    // Picks up sessions that were already being written before the app started (or after the watcher overflowed).
    private void Discover(DateTimeOffset now)
    {
        foreach ((string client, string directory) in _roots)
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            try
            {
                foreach (string path in Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.AllDirectories))
                {
                    if (now - File.GetLastWriteTimeUtc(path) <= FollowFor)
                    {
                        _touched[path] = client;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Live speed scan failed: {0}", ex.GetType().Name);
            }
        }
    }

    private void Report(IReadOnlyList<LiveOutputSpeed> speeds)
    {
        static string Key(IReadOnlyList<LiveOutputSpeed> list) =>
            string.Join('|', list.Select(speed => $"{speed.Client}:{Math.Round(speed.TokensPerSecond)}"));
        if (Key(speeds) == Key(_reported))
        {
            return;
        }

        _reported = speeds;
        _dispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                SpeedChanged?.Invoke(this, speeds);
            }
        });
    }

    /// <summary>One session log being followed: where we stopped reading and the response state so far.</summary>
    private sealed class FollowedFile(string path, string client, DateTimeOffset now)
    {
        private long _offset = -1;
        private byte[] _pending = [];

        public string Path { get; } = path;
        public ResponseSpeedTracker Tracker { get; } = new(client);
        public DateTimeOffset LastGrowth { get; private set; } = now;

        public IEnumerable<ResponseSpeed> ReadAppended(DateTimeOffset now)
        {
            List<ResponseSpeed> speeds = [];
            try
            {
                // Codex keeps its log open for writing, so share everything and read the length from the handle.
                using FileStream stream = new(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long length = stream.Length;
                bool seeding = _offset < 0;
                if (seeding)
                {
                    // Start near the end with enough context to time the response in progress.
                    _offset = Math.Max(0, length - SeedBytes);
                }
                else if (length < _offset)
                {
                    _offset = length;
                    _pending = [];
                }

                if (length == _offset)
                {
                    return speeds;
                }

                stream.Seek(_offset, SeekOrigin.Begin);
                byte[] buffer = new byte[length - _offset];
                stream.ReadExactly(buffer);
                _offset = length;
                LastGrowth = now;

                byte[] data = _pending.Length == 0 ? buffer : [.. _pending, .. buffer];
                int start = 0;
                if (seeding && length > SeedBytes)
                {
                    // The seed began mid-line; skip to the first full one.
                    start = Array.IndexOf(data, (byte)'\n') + 1;
                    if (start == 0)
                    {
                        _pending = data;
                        return speeds;
                    }
                }

                int end;
                while ((end = Array.IndexOf(data, (byte)'\n', start)) >= 0)
                {
                    if (Tracker.Read(Encoding.UTF8.GetString(data, start, end - start)) is { } speed)
                    {
                        speeds.Add(speed);
                    }

                    start = end + 1;
                }

                _pending = data[start..];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return speeds;
        }
    }
}
