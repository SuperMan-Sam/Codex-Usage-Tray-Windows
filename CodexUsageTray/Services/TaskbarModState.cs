using System.Text;
using System.Text.Json;

namespace CodexUsageTray.Services;

/// <summary>
/// The file the Windhawk taskbar mod (windhawk\codex-usage-taskbar.wh.cpp) renders: the rows, the tooltip, the font size
/// and where the app icons are. The mod only draws; what to show is decided here, as for the floating widget.
/// </summary>
internal static class TaskbarModState
{
    public const int Version = 1;

    public static string Serialize(
        IReadOnlyList<TaskbarRow> rows,
        string tooltip,
        double fontSize,
        double minimumFontSize,
        double maximumFontSize,
        IReadOnlyDictionary<string, string> icons)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            writer.WriteNumber("fontSize", fontSize);
            writer.WriteNumber("minFontSize", minimumFontSize);
            writer.WriteNumber("maxFontSize", maximumFontSize);
            writer.WriteString("tooltip", tooltip);
            writer.WriteStartObject("icons");
            foreach ((string client, string path) in icons.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteString(client, path);
            }

            writer.WriteEndObject();
            writer.WriteStartArray("rows");
            foreach (TaskbarRow row in rows)
            {
                writer.WriteStartObject();
                if (row.IconClient is { } client)
                {
                    writer.WriteString("icon", client);
                }

                writer.WriteString("lead", row.Lead);
                writer.WriteBoolean("span", row.Spans);
                writer.WriteStartArray("cells");
                foreach (TaskbarCell cell in row.Cells)
                {
                    writer.WriteStartObject();
                    writer.WriteString("text", cell.Text);
                    writer.WriteString("tone", ToneName(cell.Tone));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static string ToneName(TaskbarTone tone) => tone switch
    {
        TaskbarTone.Good => "good",
        TaskbarTone.Warning => "warning",
        TaskbarTone.Critical => "critical",
        TaskbarTone.Speed => "speed",
        _ => "muted",
    };
}
