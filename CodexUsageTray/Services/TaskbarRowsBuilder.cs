using System.Globalization;
using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.LiveSpeed;

namespace CodexUsageTray.Services;

/// <summary>How a taskbar cell is coloured; each renderer maps it to colours that suit its background.</summary>
internal enum TaskbarTone
{
    Muted,
    Good,
    Warning,
    Critical,
    Speed,
}

/// <param name="Text">Empty for a window the client does not report, so the columns stay aligned.</param>
internal sealed record TaskbarCell(string Text, TaskbarTone Tone);

/// <param name="IconClient">"codex" or "claude" to lead with that app's icon; otherwise <paramref name="Lead"/> is shown as text.</param>
/// <param name="Spans">The single cell uses the whole width after the lead instead of the shared columns.</param>
internal sealed record TaskbarRow(string? IconClient, string Lead, IReadOnlyList<TaskbarCell> Cells, bool Spans = false);

/// <summary>
/// What the taskbar shows, shared by the floating widget and the Windhawk taskbar mod. With official Claude limits on,
/// a row per client (app icon, 5-hour, weekly); otherwise Codex's 5-hour and weekly windows. Either way a row with the
/// current output speed for each of Codex and Claude that is answering.
/// </summary>
internal static class TaskbarRowsBuilder
{
    public static IReadOnlyList<TaskbarRow> Build(
        UsageSnapshot snapshot,
        ClaudeLimitsSnapshot? claudeLimits,
        IReadOnlyList<LiveOutputSpeed> speeds,
        DateTimeOffset now)
    {
        bool stale = snapshot.IsStale(now);
        // A missing 5-hour window is left blank (Codex often reports none) so the weekly figures stay aligned.
        TaskbarCell Percent(int value, bool blankWhenMissing) =>
            new(value < 0 && blankWhenMissing ? string.Empty : FormatCompactPercent(value), stale ? TaskbarTone.Muted : ToneFor(value));

        List<TaskbarRow> rows = [];
        if (claudeLimits is { } claude)
        {
            (ClaudeLimit? fiveHour, ClaudeLimit? weekly) = PickClaudeWindows(claude);
            rows.Add(new TaskbarRow("codex", AppText.TaskbarCodexLabel,
                [Percent(snapshot.FiveHourLimit?.PercentRemaining ?? -1, true), Percent(snapshot.WeeklyLimit?.PercentRemaining ?? -1, false)]));
            rows.Add(new TaskbarRow("claude", AppText.TaskbarClaudeLabel,
                [Percent(fiveHour is null ? -1 : 100 - fiveHour.UsedPercent, true), Percent(weekly is null ? -1 : 100 - weekly.UsedPercent, false)]));
        }
        else
        {
            if (snapshot.FiveHourLimit is { } fiveHour)
            {
                rows.Add(new TaskbarRow(null, AppText.TaskbarFiveHourLabel, [Percent(fiveHour.PercentRemaining, false)]));
            }

            rows.Add(new TaskbarRow(null, AppText.TaskbarWeeklyLabel, [Percent(snapshot.WeeklyLimit?.PercentRemaining ?? -1, false)]));
        }

        // Same order as the usage rows: Codex, then Claude.
        foreach (LiveOutputSpeed speed in speeds.OrderBy(speed => speed.Client == "codex" ? 0 : 1))
        {
            rows.Add(new TaskbarRow(speed.Client, AppText.ClientName(speed.Client),
                [new TaskbarCell(AppText.FormatTaskbarSpeed(speed.TokensPerSecond), TaskbarTone.Speed)], Spans: true));
        }

        return rows;
    }

    /// <summary>One line per client with what is left of each window and when it resets, then the speeds.</summary>
    public static string BuildTooltip(
        UsageSnapshot snapshot,
        ClaudeLimitsSnapshot? claudeLimits,
        IReadOnlyList<LiveOutputSpeed> speeds,
        DateTimeOffset now)
    {
        List<string> lines =
        [
            FormatClientLine(AppText.TaskbarCodexLabel,
                Window(snapshot.FiveHourLimit?.PercentRemaining, snapshot.FiveHourLimit?.ResetsAt),
                Window(snapshot.WeeklyLimit?.PercentRemaining, snapshot.WeeklyLimit?.ResetsAt), now),
        ];

        if (claudeLimits is { } claude)
        {
            (ClaudeLimit? fiveHour, ClaudeLimit? weekly) = PickClaudeWindows(claude);
            lines.Add(FormatClientLine(AppText.TaskbarClaudeLabel,
                Window(fiveHour is null ? null : 100 - fiveHour.UsedPercent, fiveHour?.ResetsAt),
                Window(weekly is null ? null : 100 - weekly.UsedPercent, weekly?.ResetsAt), now));
        }

        if (snapshot.IsStale(now))
        {
            lines.Add(AppText.TaskbarTooltipStale);
        }

        foreach (LiveOutputSpeed speed in speeds.OrderBy(speed => speed.Client == "codex" ? 0 : 1))
        {
            lines.Add(AppText.FormatTaskbarTooltipSpeed(AppText.ClientName(speed.Client), AppText.FormatTaskbarSpeed(speed.TokensPerSecond)));
        }

        lines.Add(AppText.TaskbarTooltipHint);
        return string.Join(Environment.NewLine, lines);
    }

    public static string FormatCompactPercent(int percent)
    {
        return percent >= 0 ? $"{percent}%" : "--";
    }

    public static TaskbarTone ToneFor(int percent)
    {
        return percent switch
        {
            < 0 => TaskbarTone.Muted,
            <= 10 => TaskbarTone.Critical,
            <= 20 => TaskbarTone.Warning,
            _ => TaskbarTone.Good,
        };
    }

    // The all-models weekly limit; a model-scoped one (e.g. Opus only) is the fallback.
    private static (ClaudeLimit? FiveHour, ClaudeLimit? Weekly) PickClaudeWindows(ClaudeLimitsSnapshot claude)
    {
        ClaudeLimit? fiveHour = claude.Limits.FirstOrDefault(limit => limit.WindowMinutes == 300);
        ClaudeLimit? weekly = claude.Limits.FirstOrDefault(limit => limit.WindowMinutes == 10080 && limit.Scope is null)
            ?? claude.Limits.FirstOrDefault(limit => limit.WindowMinutes == 10080);
        return (fiveHour, weekly);
    }

    private static (int? Percent, DateTimeOffset? ResetsAt) Window(int? percent, DateTimeOffset? resetsAt) => (percent, resetsAt);

    private static string FormatClientLine(
        string client,
        (int? Percent, DateTimeOffset? ResetsAt) fiveHour,
        (int? Percent, DateTimeOffset? ResetsAt) weekly,
        DateTimeOffset now)
    {
        List<string> parts = [];
        if (fiveHour.Percent is not null)
        {
            parts.Add(FormatWindow(AppText.TaskbarTooltipFiveHour, fiveHour, now));
        }

        parts.Add(FormatWindow(AppText.TaskbarTooltipWeekly, weekly, now));
        return $"{client}  {string.Join("  ", parts)}";
    }

    private static string FormatWindow(string name, (int? Percent, DateTimeOffset? ResetsAt) window, DateTimeOffset now)
    {
        string percent = FormatCompactPercent(window.Percent ?? -1);
        return window.ResetsAt is { } reset
            ? AppText.FormatTaskbarTooltipWindow(name, percent, FormatReset(reset, now))
            : AppText.FormatTaskbarTooltipWindow(name, percent, null);
    }

    // Today's resets show the time only; later ones the date as well.
    private static string FormatReset(DateTimeOffset reset, DateTimeOffset now)
    {
        DateTime local = reset.ToLocalTime().DateTime;
        string format = local.Date == now.ToLocalTime().Date ? "HH:mm" : "M/d HH:mm";
        return local.ToString(format, CultureInfo.InvariantCulture);
    }
}
