using System.Globalization;
using System.Text.Json;

namespace CodexUsageTray.Core.Services.LiveSpeed;

/// <summary>One finished model response: output tokens over the time from its request (prompt or tool result) to its end.</summary>
public sealed record ResponseSpeed(string Client, DateTimeOffset CompletedAt, long OutputTokens, TimeSpan Duration)
{
    public double TokensPerSecond => Duration.TotalSeconds <= 0 ? 0 : OutputTokens / Duration.TotalSeconds;
}

/// <summary>
/// Follows one Codex or Claude session log as lines are appended and reports each finished response. The time includes
/// waiting for the first token, so it reads a little lower than the model's pure generation speed.
/// </summary>
public sealed class ResponseSpeedTracker(string client)
{
    private static readonly TimeSpan MinimumDuration = TimeSpan.FromMilliseconds(300);
    private const double MaximumTokensPerSecond = 2000;

    private DateTimeOffset? _requestAt;
    private string? _messageId;
    private DateTimeOffset? _messageStart;
    private DateTimeOffset _messageEnd;
    private long _messageOutput;

    public string Client => client;

    /// <summary>Feeds one log line; returns a response this line completed, if any.</summary>
    public ResponseSpeed? Read(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !TryGetTimestamp(root, out DateTimeOffset at))
            {
                return null;
            }

            return client == "claude" ? ReadClaude(root, at) : ReadCodex(root, at);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Claude writes a response block by block, every line carrying the message's usage, so a response is only known to
    /// be finished when the next one starts or no new line arrived for it for <paramref name="quiet"/>.
    /// </summary>
    public ResponseSpeed? Flush(DateTimeOffset now, TimeSpan quiet) =>
        _messageId is not null && now - _messageEnd >= quiet ? CloseMessage() : null;

    private ResponseSpeed? ReadClaude(JsonElement root, DateTimeOffset at)
    {
        string? type = GetString(root, "type");
        if (type == "user")
        {
            // A prompt or tool result. Tool results can arrive while the previous message is still streaming, so the
            // latest one before the next message's first line is that message's request time.
            _requestAt = at;
            return null;
        }

        if (type != "assistant" || !root.TryGetProperty("message", out JsonElement message) || message.ValueKind != JsonValueKind.Object
            || GetString(message, "id") is not string id)
        {
            return null;
        }

        long output = message.TryGetProperty("usage", out JsonElement usage) && usage.ValueKind == JsonValueKind.Object
            ? GetLong(usage, "output_tokens")
            : 0;
        if (id == _messageId)
        {
            if (at > _messageEnd) { _messageEnd = at; }
            _messageOutput = Math.Max(_messageOutput, output);
            return null;
        }

        ResponseSpeed? finished = CloseMessage();
        _messageId = id;
        _messageStart = _requestAt;
        _messageEnd = at;
        _messageOutput = output;
        return finished;
    }

    private ResponseSpeed? CloseMessage()
    {
        ResponseSpeed? speed = _messageStart is DateTimeOffset start ? Create(start, _messageEnd, _messageOutput) : null;
        _messageId = null;
        _messageStart = null;
        _messageOutput = 0;
        return speed;
    }

    private ResponseSpeed? ReadCodex(JsonElement root, DateTimeOffset at)
    {
        string? type = GetString(root, "type");
        if (!root.TryGetProperty("payload", out JsonElement payload) || payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? payloadType = GetString(payload, "type");
        bool isRequest = type switch
        {
            "response_item" => payloadType is "function_call_output" or "custom_tool_call_output"
                || (payloadType == "message" && GetString(payload, "role") == "user"),
            "event_msg" => payloadType is "user_message" or "task_started",
            _ => false,
        };
        if (isRequest)
        {
            _requestAt = at;
            return null;
        }

        // Written once per model response, right when it finishes. Older Codex builds lack it and simply report nothing.
        if (type != "token_usage_record" || !payload.TryGetProperty("usage", out JsonElement usage) || usage.ValueKind != JsonValueKind.Object
            || _requestAt is not DateTimeOffset start)
        {
            return null;
        }

        _requestAt = null;
        return Create(start, at, GetLong(usage, "output_tokens"));
    }

    private ResponseSpeed? Create(DateTimeOffset start, DateTimeOffset end, long output)
    {
        TimeSpan duration = end - start;
        if (output <= 0 || duration < MinimumDuration || output / duration.TotalSeconds > MaximumTokensPerSecond)
        {
            return null;
        }

        return new ResponseSpeed(client, end, output, duration);
    }

    private static bool TryGetTimestamp(JsonElement root, out DateTimeOffset at)
    {
        at = default;
        return GetString(root, "timestamp") is string text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long GetLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : 0;
}
