namespace CodexUsageTray.Core.Models;

public sealed record TokenUsageFilter(DateOnly? From = null, DateOnly? Through = null, string? Workspace = null, string? Model = null, string? Mode = null)
{
    public bool IsEmpty => From is null && Through is null && string.IsNullOrWhiteSpace(Workspace)
        && string.IsNullOrWhiteSpace(Model) && string.IsNullOrWhiteSpace(Mode);

    public bool Matches(TokenUsageEntry entry)
    {
        if (From is not null || Through is not null)
        {
            DateOnly day = DateOnly.FromDateTime(entry.Timestamp.LocalDateTime);
            if ((From is not null && day < From) || (Through is not null && day > Through)) { return false; }
        }
        if (!string.IsNullOrWhiteSpace(Workspace) && !string.Equals(entry.WorkspaceKey ?? entry.WorkspaceLabel, Workspace, StringComparison.OrdinalIgnoreCase)) { return false; }
        if (!string.IsNullOrWhiteSpace(Model) && !string.Equals(entry.Model, Model, StringComparison.OrdinalIgnoreCase)) { return false; }
        if (string.IsNullOrWhiteSpace(Mode)) { return true; }
        string mode = entry.RequestedServiceTier?.ToLowerInvariant() switch { "fast" or "priority" => "fast", "default" => "standard", _ => "unknown" };
        return entry.Client == "codex" && Mode == mode;
    }
}
