using System.IO.Compression;
using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

// Binary scan cache. Session, model and path strings repeat on every entry, so each distinct
// string is written once and referenced by id; reading back also shares those string instances.
public sealed partial class TokenUsageScanner
{
    private const uint CacheMagic = 0x43545543; // "CUTC"

    private static Dictionary<string, CachedFile>? ReadCacheFile(string path)
    {
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using GZipStream gzip = new(file, CompressionMode.Decompress);
        using BufferedStream buffered = new(gzip, 1 << 16);
        using BinaryReader reader = new(buffered);
        if (reader.ReadUInt32() != CacheMagic || reader.ReadInt32() != CacheVersion)
        {
            return null;
        }

        StringTableReader strings = new(reader);
        int fileCount = reader.ReadInt32();
        Dictionary<string, CachedFile> files = new(fileCount, StringComparer.OrdinalIgnoreCase);
        for (int fileIndex = 0; fileIndex < fileCount; fileIndex++)
        {
            string key = strings.Required();
            TokenFileFingerprint fingerprint = new(reader.ReadInt64(), ReadUtc(reader), ReadUtc(reader), reader.ReadInt64(), ReadUtc(reader));

            TokenUsageEntry[] entries = new TokenUsageEntry[reader.ReadInt32()];
            for (int index = 0; index < entries.Length; index++)
            {
                entries[index] = ReadEntry(reader, strings);
            }

            WeeklyQuotaSample[] samples = new WeeklyQuotaSample[reader.ReadInt32()];
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = new WeeklyQuotaSample(reader.ReadInt64(), reader.ReadDecimal(), ReadOffset(reader), ReadOffset(reader));
            }

            CodexParseCheckpoint? checkpoint = reader.ReadBoolean() ? ReadCheckpoint(reader, strings) : null;
            int parserVersion = reader.Read7BitEncodedInt();
            files[key] = new CachedFile(fingerprint, entries) { WeeklyQuotaSamples = samples, Checkpoint = checkpoint, ParserVersion = parserVersion };
        }

        return files;
    }

    private static void WriteCacheFile(Stream stream, Dictionary<string, CachedFile> files)
    {
        using GZipStream gzip = new(stream, CompressionLevel.Fastest);
        using BufferedStream buffered = new(gzip, 1 << 16);
        using BinaryWriter writer = new(buffered);
        writer.Write(CacheMagic);
        writer.Write(CacheVersion);
        StringTableWriter strings = new(writer);
        writer.Write(files.Count);
        foreach ((string key, CachedFile cached) in files)
        {
            strings.Write(key);
            TokenFileFingerprint fingerprint = cached.Fingerprint;
            writer.Write(fingerprint.Length);
            writer.Write(fingerprint.LastWriteTimeUtc.Ticks);
            writer.Write(fingerprint.CreationTimeUtc.Ticks);
            writer.Write(fingerprint.WalLength);
            writer.Write(fingerprint.WalLastWriteTimeUtc.Ticks);

            writer.Write(cached.Entries.Count);
            foreach (TokenUsageEntry entry in cached.Entries)
            {
                WriteEntry(writer, strings, entry);
            }

            writer.Write(cached.WeeklyQuotaSamples.Count);
            foreach (WeeklyQuotaSample sample in cached.WeeklyQuotaSamples)
            {
                writer.Write(sample.ResetsAt);
                writer.Write(sample.UsedPercent);
                WriteOffset(writer, sample.FirstObservedAt);
                WriteOffset(writer, sample.LastObservedAt);
            }

            writer.Write(cached.Checkpoint is not null);
            if (cached.Checkpoint is CodexParseCheckpoint checkpoint)
            {
                WriteCheckpoint(writer, strings, checkpoint);
            }

            writer.Write7BitEncodedInt(cached.ParserVersion);
        }
    }

    private static TokenUsageEntry ReadEntry(BinaryReader reader, StringTableReader strings)
    {
        string client = strings.Required();
        string model = strings.Required();
        string provider = strings.Required();
        string sessionId = strings.Required();
        string? workspaceKey = strings.Optional();
        string? workspaceLabel = strings.Optional();
        DateTimeOffset timestamp = ReadOffset(reader);
        TokenBreakdown tokens = new(reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt64(),
            reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt64());
        int messageCount = reader.Read7BitEncodedInt();
        string? agent = strings.Optional();
        decimal? cost = reader.ReadBoolean() ? reader.ReadDecimal() : null;
        return new TokenUsageEntry(client, model, provider, sessionId, workspaceKey, workspaceLabel, timestamp, tokens, messageCount,
            agent, cost, strings.Optional(), strings.Optional())
        {
            CodexThreadId = strings.Optional(),
            TurnId = strings.Optional(),
            RequestedServiceTier = strings.Optional(),
            CacheWrite1h = reader.Read7BitEncodedInt64(),
        };
    }

    private static void WriteEntry(BinaryWriter writer, StringTableWriter strings, TokenUsageEntry entry)
    {
        strings.Write(entry.Client);
        strings.Write(entry.Model);
        strings.Write(entry.Provider);
        strings.Write(entry.SessionId);
        strings.Write(entry.WorkspaceKey);
        strings.Write(entry.WorkspaceLabel);
        WriteOffset(writer, entry.Timestamp);
        writer.Write7BitEncodedInt64(entry.Tokens.Input);
        writer.Write7BitEncodedInt64(entry.Tokens.Output);
        writer.Write7BitEncodedInt64(entry.Tokens.CacheRead);
        writer.Write7BitEncodedInt64(entry.Tokens.CacheWrite);
        writer.Write7BitEncodedInt64(entry.Tokens.Reasoning);
        writer.Write7BitEncodedInt(entry.MessageCount);
        strings.Write(entry.Agent);
        writer.Write(entry.Cost is not null);
        if (entry.Cost is decimal cost)
        {
            writer.Write(cost);
        }

        strings.Write(entry.CostSource);
        strings.Write(entry.SourcePath);
        strings.Write(entry.CodexThreadId);
        strings.Write(entry.TurnId);
        strings.Write(entry.RequestedServiceTier);
        writer.Write7BitEncodedInt64(entry.CacheWrite1h);
    }

    private static CodexParseCheckpoint ReadCheckpoint(BinaryReader reader, StringTableReader strings)
    {
        long offset = reader.ReadInt64();
        DateTime creation = ReadUtc(reader);
        string prefixHash = strings.Required();
        string tailHash = strings.Required();
        string sessionId = strings.Required();
        string model = strings.Required();
        string provider = strings.Required();
        string? workspace = strings.Optional();
        TokenUsageFileParser.CodexTotals? totals = reader.ReadBoolean()
            ? new TokenUsageFileParser.CodexTotals(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64())
            : null;
        CodexParserState state = new(sessionId, model, provider, workspace, totals, strings.Optional(), strings.Optional(), strings.Optional());
        if (offset < 0 || prefixHash.Length == 0 || tailHash.Length == 0)
        {
            throw new InvalidDataException("Invalid Codex checkpoint.");
        }

        return new CodexParseCheckpoint(offset, creation, prefixHash, tailHash, state);
    }

    private static void WriteCheckpoint(BinaryWriter writer, StringTableWriter strings, CodexParseCheckpoint checkpoint)
    {
        writer.Write(checkpoint.Offset);
        writer.Write(checkpoint.CreationTimeUtc.Ticks);
        strings.Write(checkpoint.PrefixHash);
        strings.Write(checkpoint.TailHash);
        CodexParserState state = checkpoint.State;
        strings.Write(state.SessionId);
        strings.Write(state.Model);
        strings.Write(state.Provider);
        strings.Write(state.Workspace);
        writer.Write(state.PreviousTotals is not null);
        if (state.PreviousTotals is TokenUsageFileParser.CodexTotals totals)
        {
            writer.Write(totals.Input);
            writer.Write(totals.Output);
            writer.Write(totals.CacheRead);
            writer.Write(totals.Reasoning);
        }

        strings.Write(state.ThreadId);
        strings.Write(state.TurnId);
        strings.Write(state.RequestedServiceTier);
    }

    private static DateTime ReadUtc(BinaryReader reader) => new(reader.ReadInt64(), DateTimeKind.Utc);

    private static DateTimeOffset ReadOffset(BinaryReader reader) =>
        new(reader.ReadInt64(), TimeSpan.FromMinutes(reader.ReadInt16()));

    private static void WriteOffset(BinaryWriter writer, DateTimeOffset value)
    {
        writer.Write(value.Ticks);
        writer.Write((short)value.TotalOffsetMinutes);
    }

    // Id 0 is null; a not-yet-seen id is immediately followed by its string.
    private sealed class StringTableWriter(BinaryWriter writer)
    {
        private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);

        public void Write(string? value)
        {
            if (value is null)
            {
                writer.Write7BitEncodedInt(0);
                return;
            }

            if (_ids.TryGetValue(value, out int id))
            {
                writer.Write7BitEncodedInt(id);
                return;
            }

            id = _ids.Count + 1;
            _ids[value] = id;
            writer.Write7BitEncodedInt(id);
            writer.Write(value);
        }
    }

    private sealed class StringTableReader(BinaryReader reader)
    {
        private readonly List<string> _values = [];

        public string Required() => Optional() ?? throw new InvalidDataException("Missing required cache string.");

        public string? Optional()
        {
            int id = reader.Read7BitEncodedInt();
            if (id == 0)
            {
                return null;
            }

            if (id == _values.Count + 1)
            {
                _values.Add(reader.ReadString());
            }
            else if (id > _values.Count)
            {
                throw new InvalidDataException("Cache string id out of range.");
            }

            return _values[id - 1];
        }
    }
}
