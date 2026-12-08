# 1.6.2

- Works with the Windhawk mod in `windhawk\codex-usage-taskbar.wh.cpp` (install with `windhawk\Install-CodexUsageTaskbarMod.ps1`), which draws the taskbar rows inside the Windows 11 taskbar itself, left of the notification area: the taskbar lays out around it (its buttons make room), and it follows the taskbar's light or dark theme, auto-hide and full-screen hiding, with the taskbar buttons' hover look and a tooltip listing each window's reset time. Click opens the details flyout centred above it, double-click the main window, right-click the menu.
- While the mod is active the app hides its floating widget and writes the rows to `%LOCALAPPDATA%\CodexUsageTray	askbar-mod\state.json` (with copies of the Codex and Claude icons); when the mod is turned off or Windhawk is not running, the floating widget comes back within a few seconds.
- What the taskbar shows is now decided in one place (`TaskbarRowsBuilder`) for both the floating widget and the mod.

# 1.5.5

- A "Sign in to Claude" button appears right under the "Claude · plan limits" row when the Claude Code sign-in is missing, has lapsed or could not be renewed. It opens a console running `claude auth login --claudeai` (the browser handles the sign-in); the console closes on success, stays open on failure, and the limits are re-read once it closes.

# 1.5.3

- Claude plan limits no longer go stale after the sign-in token expires (about every 8 hours): the app runs the Claude Code CLI once (a one-word Haiku prompt, outside any project) so it renews the token, at most every 10 minutes, and logs the outcome to claude-token-refresh.log. This replaces the separate refresh script, which could stop without notice.
- When the refresh token itself has expired (about a month after signing in) the panel says to run `claude auth login` instead of "sign-in expired".

# 1.5.2

- When Codex and Claude are both answering, the taskbar shows a speed row for each (Codex first). With four rows the widget uses nearly the full taskbar height.
- The widget is sized for the font it actually draws with (capped by the row height) instead of the preferred font size, so it no longer leaves wide empty margins.

# 1.5.0

- Live output speed on the taskbar: while Codex or Claude is answering, a row shows the app icon and its tokens per second, taken from the session logs as each response finishes (output tokens over the time from the prompt or tool result to the end of the response; recent responses of the last minute weighted together, replies under 64 tokens ignored when longer ones exist). It disappears after three minutes without a response.
- The taskbar widget now prefers the gap left of the Start button (after the Widgets button with centred icons), which does not move as windows open and close, and falls back to the gap before the notification area.

# 1.4.2

- Taskbar rows start with the Codex and Claude app icons (read from the installed apps, nothing bundled; the name is shown if an app is missing), followed by aligned 5-hour and weekly columns. Codex leaves the 5-hour cell blank when it reports no such window.
- Windows 11: the widget finds where the taskbar buttons really end through UI Automation (the legacy task list window keeps a stale size), shrinks its text to fit the free space and hides instead of covering a button.

# 1.4.1

- With official Claude limits on, the taskbar shows one line per client, "Codex 89%" and "Claude 88%", each the remaining share of that client's tightest window (model-scoped Claude limits excluded). With them off it keeps the Codex 5h / weekly lines.

# 1.4.0

- New usage panel modelled on Claude's usage popup, for Codex and Claude together: limit bars with a pace forecast ("runs out around Mon 18:00"), a session view with a picker, input/output/cache breakdown, "What's using your limits?" with click-through to the sessions behind each figure and to a project, and a context-aware tip.
- Single-click the tray icon for a compact flyout of the same panel; double-click still opens the main window.
- Daily usage chart (7/30 days, cost or tokens) split by Codex and Claude. Projects, models and quota cycles merge into one Details tab.
- The overview always lists Codex and Claude limits together; when Codex has not reported a window or the Claude plan limits are off or still loading, the row says so instead of disappearing.
- Optional official Claude plan limits (off by default): reads only the Claude Code sign-in token and sends it only to api.anthropic.com. The taskbar shows Claude's 5-hour figure when Codex reports none, and a single weekly line instead of "5h--".
- Fixes: Claude requests were counted once per content block (~2x); Claude cache reads were dropped (input excludes cache in Anthropic logs); 1-hour cache writes are priced at 2x input; Codex sessions were split per message (150k "sessions" instead of ~3k).
- Faster: binary scan cache (cold start 5.2 s -> ~1 s, 594 MB -> ~180 MB), parallel full rebuild (169 s -> ~30 s), refreshes with unchanged logs reuse pricing and aggregation, cache saved in the background and flushed on exit, per-client parser versions so a parser fix only rescans that client, and old cache files are removed after 7 days unused.

# 1.3.0

- Compact overview with quota rings, tokens, requested Fast tokens, estimated cost, and recorded weekly quota use. Detailed explanations move to diagnostics and tooltips.
- Read quotas through the installed Codex app-server, with an embedded official-page fallback. Keep separate limit buckets, missing windows, source, last successful update, and stale status.
- Resume appended Codex logs from persisted parser checkpoints. Detect truncation and changed boundary fingerprints, recover partial writes, and expose scan timing, bytes read, cache hits, and process memory.
- Add recorded weekly cycle details, mode coverage, custom dates, project/model/mode filters, and CSV export of the displayed range.
- Add optional low-quota and recovery notifications with per-cycle deduplication and cooldown. Notifications are off by default.
- Refresh after resume; position taskbar text on the main window's monitor and use that taskbar's DPI. Stale values are gray.
- Validate release contents before installation, retain the previous layout, upgrade without uninstalling first, and support `Install-CodexUsageTray.ps1 -Rollback`.

Fast describes the requested service tier, not a billed tier. Weekly history sums observed cycle peaks and can be incomplete. Costs are estimates. Missing values remain unknown.
