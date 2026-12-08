using System.Globalization;
using System.Text;
using CodexUsageTray.Core.Models;

namespace CodexUsageTray.Core.Services.TokenMeter;

public static class TokenCsvExporter
{
    public static string Export(IEnumerable<TokenUsageEntry> entries)
    {
        StringBuilder csv = new("timestamp,client,project,model,mode,input,output,cache_read,cache_write,reasoning,total,cost_usd,session\r\n");
        foreach (TokenUsageEntry entry in entries)
        {
            string mode = entry.RequestedServiceTier?.ToLowerInvariant() switch { "priority" or "fast" => "fast", "default" => "standard", _ => "unknown" };
            csv.AppendJoin(',', new[]
            {
                Escape(entry.Timestamp.ToString("O", CultureInfo.InvariantCulture)), Escape(entry.Client),
                Escape(entry.WorkspaceKey ?? entry.WorkspaceLabel ?? string.Empty), Escape(entry.Model), Escape(mode),
                entry.Tokens.Input.ToString(CultureInfo.InvariantCulture), entry.Tokens.Output.ToString(CultureInfo.InvariantCulture),
                entry.Tokens.CacheRead.ToString(CultureInfo.InvariantCulture), entry.Tokens.CacheWrite.ToString(CultureInfo.InvariantCulture),
                entry.Tokens.Reasoning.ToString(CultureInfo.InvariantCulture), entry.Tokens.Total.ToString(CultureInfo.InvariantCulture),
                entry.Cost?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, Escape(entry.SessionId),
            });
            csv.Append("\r\n");
        }

        return csv.ToString();
    }

    private static string Escape(string value)
    {
        if (value.TrimStart().StartsWithAnyFormulaPrefix()) { value = "'" + value; }
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static bool StartsWithAnyFormulaPrefix(this string value) => value.Length > 0 && "=+-@".Contains(value[0], StringComparison.Ordinal);
}
