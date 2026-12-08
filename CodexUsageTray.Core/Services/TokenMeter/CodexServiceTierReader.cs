using System.Text.RegularExpressions;
using CodexUsageTray.Core.Models;
using Microsoft.Data.Sqlite;

namespace CodexUsageTray.Core.Services.TokenMeter;

// Debug logs describe the requested mode, not the tier actually billed by the server.
public sealed partial class CodexServiceTierReader
{
    private readonly Dictionary<(string Thread, string Turn), string?> _tiers = new();
    private string? _databasePath;
    private DateTime _creationTime;
    private long _lastId;
    private Dictionary<TokenUsageEntry, TokenUsageEntry> _applied = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<TokenUsageEntry>? _lastInput;
    private long _tiersVersion;
    private List<TokenUsageEntry>? _lastOutput;

    public IReadOnlyList<TokenUsageEntry> Apply(
        IReadOnlyList<TokenUsageEntry> entries,
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        long version = _tiersVersion;
        Refresh(databasePath, cancellationToken);
        bool tiersChanged = version != _tiersVersion;
        if (!tiersChanged && ReferenceEquals(entries, _lastInput) && _lastOutput is not null)
        {
            return _lastOutput;
        }

        List<TokenUsageEntry> result = new(entries.Count);
        // Reuse last refresh's copies so unchanged entries keep their identity (and downstream caches stay valid).
        Dictionary<TokenUsageEntry, TokenUsageEntry> applied = new(ReferenceEqualityComparer.Instance);
        foreach (TokenUsageEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Client == "codex" && entry.RequestedServiceTier is null
                && entry.CodexThreadId is { } thread && entry.TurnId is { } turn
                && _tiers.TryGetValue((thread, turn), out string? tier))
            {
                if (!_applied.TryGetValue(entry, out TokenUsageEntry? copy) || copy.RequestedServiceTier != tier)
                {
                    copy = entry with { RequestedServiceTier = tier };
                }

                applied[entry] = copy;
                result.Add(copy);
            }
            else
            {
                result.Add(entry);
            }
        }

        _applied = applied;
        _lastInput = entries;
        _lastOutput = result;
        return result;
    }

    private void Refresh(string databasePath, CancellationToken cancellationToken)
    {
        try
        {
            DateTime creationTime = File.GetCreationTimeUtc(databasePath);
            if (_databasePath != databasePath || _creationTime != creationTime || !File.Exists(databasePath))
            {
                if (_tiers.Count > 0 || _lastId != 0)
                {
                    _tiersVersion++;
                }

                _tiers.Clear();
                _lastId = 0;
                _databasePath = databasePath;
                _creationTime = creationTime;
            }
            if (!File.Exists(databasePath))
            {
                return;
            }

            using SqliteConnection connection = new(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 1,
            }.ToString());
            connection.Open();
            using SqliteCommand maximum = connection.CreateCommand();
            maximum.CommandText = "SELECT COALESCE(MAX(id), 0) FROM logs";
            long maxId = Convert.ToInt64(maximum.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            if (maxId < _lastId)
            {
                if (_tiers.Count > 0 || _lastId != 0)
                {
                    _tiersVersion++;
                }

                _tiers.Clear();
                _lastId = 0;
            }
            if (maxId == _lastId)
            {
                return;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT thread_id, feedback_log_body FROM logs
                WHERE id > $after AND id <= $through
                  AND target = 'codex_core::session::handlers'
                  AND thread_id IS NOT NULL
                ORDER BY id
                """;
            command.Parameters.AddWithValue("$after", _lastId);
            command.Parameters.AddWithValue("$through", maxId);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(1))
                {
                    continue;
                }
                string body = reader.GetString(1);
                Match submission = SubmissionPattern().Match(body);
                if (!submission.Success)
                {
                    continue;
                }
                // Skip quoted input/tool text, which may itself mention service_tier.
                const string settingsMarker = "thread_settings: ThreadSettingsOverrides {";
                int settings = FindOutsideStrings(body, settingsMarker, submission.Index + submission.Length);
                int tierStart = settings < 0 ? -1 : FindOutsideStrings(body, "service_tier: ", settings + settingsMarker.Length, stopAtClosingBrace: true);
                if (tierStart >= 0)
                {
                    Match tier = TierPattern().Match(body, tierStart);
                    if (tier.Success)
                    {
                        // None means unspecified/default settings, not proof of Standard mode.
                        var key = (reader.GetString(0), submission.Groups["turn"].Value);
                        string? value = tier.Groups["tier"].Success ? tier.Groups["tier"].Value : null;
                        if (!_tiers.TryGetValue(key, out string? existing) || existing != value)
                        {
                            _tiers[key] = value;
                            _tiersVersion++;
                        }
                    }
                }
            }
            _lastId = maxId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Mode metadata is optional; never hide token usage when logs are unavailable.
            System.Diagnostics.Trace.TraceWarning("Codex mode metadata unavailable: {0}", ex.Message);
        }
    }

    private static int FindOutsideStrings(string text, string value, int start, bool stopAtClosingBrace = false)
    {
        bool quoted = false;
        int depth = 0;
        for (int index = start; index < text.Length; index++)
        {
            if (quoted && text[index] == '\\')
            {
                index++;
            }
            else if (text[index] == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && stopAtClosingBrace && text[index] == '}')
            {
                if (depth-- == 0)
                {
                    return -1;
                }
            }
            else if (!quoted && stopAtClosingBrace && text[index] == '{')
            {
                depth++;
            }
            else if (!quoted && depth == 0 && text.AsSpan(index).StartsWith(value, StringComparison.Ordinal))
            {
                return index;
            }
        }
        return -1;
    }

    [GeneratedRegex("(?:^|: )Submission sub=Submission \\{ id: \"(?<turn>[0-9a-f-]{36})\", op: TurnInput \\{", RegexOptions.CultureInvariant)]
    private static partial Regex SubmissionPattern();

    [GeneratedRegex("\\Gservice_tier: (?:Some\\(Some\\(\"(?<tier>[^\"]+)\"\\)\\)|Some\\(None\\)|None)", RegexOptions.CultureInvariant)]
    private static partial Regex TierPattern();
}
