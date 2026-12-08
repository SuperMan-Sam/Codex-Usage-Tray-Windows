# Codex Usage Tray for Windows

[简体中文](README.md) · **English**

See how much Codex and Claude quota you have left and when it resets, right on the Windows taskbar. Click the tray icon to check your latest session, or open the main window to explore local token usage and estimated costs by project, model, and date.

## Quick start

**Run 1.6.2 from source.** Install the .NET 10 SDK, WinUI build tools, and the WebView2 Runtime, then open PowerShell at the repository root. The first command builds and registers the app. The second opens its main window.

```powershell
.\RegisterCodexUsageWidget.ps1
.\StartCodexUsageTray.cmd
```

If you use Codex, you can also ask it to “Set up https://github.com/SuperMan-Sam/Codex-Usage-Tray-Windows for me.” On first launch, the app uses your existing Codex CLI sign-in to read quota. If sign-in is needed, open the official usage page from the app, sign in, and select **Refresh**. On Windows 11, press `Win+W`, choose **Add widgets**, and pin `Codex Usage`. The widget displays the tray app’s last successful refresh.

### Install a release package

Choose a version on [GitHub Releases](https://github.com/SuperMan-Sam/Codex-Usage-Tray-Windows/releases), download its Windows x64 ZIP, extract it, and run `Install-CodexUsageTray.cmd`. The release package includes the runtime and does not require the .NET SDK. Keep the extracted folder because Windows launches the registered app from there. Check the release tag when downloading. The screenshots in this README show source version 1.6.2.

Packages built from the 1.6.2 source support the commands below. The installer saves the previous layout before an upgrade and restores it if installation fails, preserving user settings and logs.

| Action | Run in the extracted folder |
| --- | --- |
| Validate files only | `.\Install-CodexUsageTray.ps1 -ValidateOnly` |
| Restore the previous layout | `.\Install-CodexUsageTray.ps1 -Rollback` |

## Screenshots

These screenshots show the Simplified Chinese interface in 1.6.2. Project names, usage, and costs are sample data. The app also has an English interface.

**Taskbar**

One row per client shows the remaining five-hour and weekly quota for Codex and Claude.

<img src="docs/screenshots/taskbar.png" width="190" alt="Taskbar showing remaining Codex and Claude quota" />

**Quota overview**

See quota used, reset times, and projected usage at the current pace.

<img src="docs/screenshots/overview.png" width="760" alt="Quota overview showing usage bars and reset times" />

**Daily usage**

Compare estimated costs by client and day, or switch to token counts.

<img src="docs/screenshots/daily.png" width="640" alt="Daily usage showing a stacked cost chart by day" />

**Project and model details**

See token totals by project and model.

<img src="docs/screenshots/details.png" width="760" alt="Project and model details showing token totals for sample projects and models" />

**Tray flyout**

Click the tray icon to check quota and the most recent session.

<img src="docs/screenshots/flyout.png" width="360" alt="Tray flyout showing quota and recent session statistics" />

## Taskbar, tray, and settings

- The taskbar shows **remaining** quota. The overview bars show **used** quota. The taskbar can also show live output speed while a client is responding. The default floating display follows the main window’s monitor and taskbar DPI, uses free space, and hides when space runs out.
- On Windows 11, the optional Windhawk mod embeds the readout in the primary taskbar and follows its theme and auto-hide behavior. Click to open the flyout, double-click for the main window, or right-click for the menu. Disabling the mod brings back the floating display. [Mod source and installation script](windhawk/)
- The tray icon is green under normal conditions, yellow at ≤20% remaining, and red at ≤10%. Gray indicates unknown or stale data, a required sign-in, or an unsupported state. Hover for status, or right-click to refresh, open the official page, change settings, or exit. The icon returns after Explorer restarts.
- In Settings, you can start the app with Windows, adjust the taskbar font size (7–28), and enable low-quota and recovery notifications. Notifications are off by default and require fresh data. The app refreshes quota after Windows resumes from sleep.
- Choose the system language, Simplified Chinese (`zh-CN`), or English (`en-US`). System mode uses Simplified Chinese for a Chinese Windows UI and English otherwise. The choice covers the main window, tray menu, taskbar, and widget. The embedded official page uses its own session language. Settings scrolls and wraps long paths while keeping the Close button visible.

## Token usage

Select today, the last seven days, this month, all history, or a custom local date range. Filter by project, model, and mode, then export the current results as CSV. Details include input, output, cache, and reasoning tokens, with estimated USD costs by client and model. The Chinese interface abbreviates large counts using 万 and 亿. When the official reset time is available, the app also counts Codex tokens in the current five-hour quota window.

- **Fast mode.** The app matches submission metadata in local `logs_2.sqlite` to `turn_context` / `task_started` turn IDs. It counts `priority` and `fast` as Fast, explicit `default` as Standard, and other or missing values as Unknown. The Fast share divides Fast tokens by all Codex tokens in the selected range, including Unknown. It describes the requested service tier. The server determines billing, and the mode label does not change the cost estimate. After the initial lookup, only new debug-log rows are queried, even when token files are cached. Historical coverage depends on logs still available locally.
- **Recorded weekly quota.** The app reads shared Codex weekly windows (`window_minutes = 10080` in `rate_limits`) from active and archived sessions, including quota-only events. It takes the highest observed usage in each reset cycle and adds those peaks. For example, 75% + 80% + 100% = 255%, or 2.55 full weekly allowances. Each group allows one minute of drift from its first reset timestamp. This statistic is independent of the date filter and excludes model-specific and five-hour windows. Missing logs, usage after the last observation, or distinct resets within one minute can affect accuracy.
- **Supported local sources.** OpenCode, Claude Code, Codex, Cursor, Gemini, Amp, Codebuff, Droid, OpenClaw, Pi, Kimi, Qwen, RooCode, KiloCode, Mux, Kilo, Crush, Hermes, Copilot, Goose, and Antigravity.

## Data sources and privacy

**Codex quota.** Every five minutes, the app calls `account/rateLimits/read` through the signed-in Codex CLI and requests the optional lifetime token count with `account/usage/read`. It closes the read-only app-server process after each refresh. The tray app does not read Codex’s `auth.json` or call private ChatGPT network APIs. A local account hash detects account switches. Shared quota and model-specific limits, such as Codex Spark, are tracked separately.

If the structured read fails, the app opens the [official usage page](https://chatgpt.com/codex/settings/usage) in WebView2. Cookies and session data stay in the current user’s local application data. The app parses English and Chinese reset times, including AM/PM and relative durations. It reports sign-in or parsing issues, marks the last successful reading as stale, and shows a dash for missing values. The Windows widget reads only the cached quota snapshot.

**Claude quota (off by default).** When enabled, the app reads the Claude Code `claudeAiOauth.accessToken` from local `~/.claude/.credentials.json` and sends it only to `api.anthropic.com` to query quota. The app does not save or log the token. If it expires, the app can run the Claude CLI with a short Haiku prompt to trigger renewal, at most once every ten minutes. If a fresh sign-in is needed, use the sign-in button below the Claude quota row. The quota endpoint is undocumented and may change.

**Tokens and costs.** Every minute, the app scans supported session logs locally for usage metadata such as models, timestamps, and token counts. It does not upload the logs. Estimates use public LiteLLM and OpenRouter model prices, falling back to cached prices when offline. Your provider’s bill determines the actual cost. Codex scanning covers both directories below.

```text
%USERPROFILE%\.codex\sessions
%USERPROFILE%\.codex\archived_sessions
```

Counting uses `last_token_usage` for increments and `total_token_usage` only to deduplicate and check monotonic totals. This avoids double-counting resumed or compacted sessions.

### Local files

All paths below are relative to `%LOCALAPPDATA%\CodexUsageTray`. Keep personal logs, sign-in data, settings, caches, and local build artifacts out of commits and shared copies.

```text
WebView2/
Pricing/
Pricing/token-scan-v7.bin.gz
usage-snapshot.json
settings.json
token-meter-settings.json
taskbar-mod/state.json
```

Scanning, pricing, and aggregation run in the background. The scan cache stores usage metadata and reuses unchanged files across restarts. For appended Codex JSONL, the scanner resumes with the saved model, turn, mode, and cumulative counts. Truncation or a changed file boundary triggers a rebuild. An incomplete trailing line is retried on the next file change. Diagnostics show log bytes read (excluding cache and database reads), elapsed time, cache hits, and process working set.

## Build and test

The packaged WinUI 3 app targets `net10.0-windows10.0.26100.0` and requires Windows 10 version 1809 or later with Windows App SDK support. The Widgets board requires Windows 11. Run these commands from the repository root.

```powershell
$platform = if ($env:PROCESSOR_ARCHITECTURE -eq "AMD64") { "x64" } else { $env:PROCESSOR_ARCHITECTURE }
dotnet build .\CodexUsageTray\CodexUsageTray.csproj -c Debug "-p:Platform=$platform"
dotnet test .\CodexUsageTray.Tests\CodexUsageTray.Tests.csproj -c Debug "-p:Platform=$platform"
```

To run the project you just built:

```powershell
dotnet run --no-build -c Debug "-p:Platform=$platform" --project .\CodexUsageTray\CodexUsageTray.csproj
```

Run `.\Build-CodexUsageTrayRelease.ps1` to create a package under `BundleArtifacts/`. It contains the app, installation scripts, documentation, and file checksums. Tests cover quota parsing, shared and model-specific limits, English and Chinese reset times, tray thresholds, log fixtures for each client, token aggregation, pricing cache and fallback, unknown prices, directory permissions, file locks, and the native SQLite version.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Taskbar text is too small or disappears | Increase the taskbar font size in Settings. If free space runs out, the default floating display hides. Check again after freeing space on the taskbar. |
| Official page is blank or quota is unknown | Open the official page from the main window, confirm you are signed in, and select **Refresh**. The Windows widget also needs one successful tray-app refresh. |
| Token counts differ from another tool | Compare date ranges, filters, archived-session coverage, and whether the tool counts increments from `last_token_usage`. |
| You need reset times or model-specific limits | Check the overview and diagnostics for reset times, the data source, and the last successful refresh. |

## Project layout

| Location | Contents |
| --- | --- |
| `CodexUsageTray/` | WinUI 3 app, WebView2 host, native tray icon (`Shell_NotifyIconW`), and Windows widget provider |
| `CodexUsageTray.Core/` | Quota parsing, token metering, pricing cache, and shared models |
| `CodexUsageTray.Tests/` | MSTest unit tests |
| `windhawk/` | Optional Windows 11 taskbar mod and installer |
| `StartCodexUsageTray.*`, `RegisterCodexUsageWidget.ps1` | Launcher and widget build/registration helper |

## License

The [Codex Usage Tray Non-Commercial License](LICENSE) permits personal use, learning, research, evaluation, and non-commercial modification and sharing with the license notice included. Selling the software, charging for distribution, bundling it with a commercial product or paid service, or using it primarily for commercial advantage or compensation requires separate written permission from the copyright holder.

Token metering follows behavior and compatibility work from the MIT-licensed [tokscale](https://github.com/junhoyeo/tokscale) project. See the [third-party notices](THIRD_PARTY_NOTICES.md).
