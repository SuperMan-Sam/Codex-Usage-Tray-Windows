using CodexUsageTray.Core.Models;
using CodexUsageTray.Services;

namespace CodexUsageTray;

internal static partial class AppText
{
    public const string UsageUrl = "https://chatgpt.com/codex/settings/usage";

    public static string AppName => Text("Codex 用量托盘", "Codex Usage Tray");

    public static string CodexUsageTitle => Text("Codex 用量", "Codex Usage");

    public static string Refresh => Text("刷新", "Refresh");

    public static string RefreshUsageAutomationName => Text("刷新 Codex 用量", "Refresh Codex usage");

    public static string OpenUsagePage => Text("打开用量页面", "Open usage page");

    public static string OpenUsagePageAutomationName => Text("打开 Codex 用量页面", "Open Codex usage page");

    public static string Settings => Text("设置", "Settings");

    public static string FastModeTokens => Resource("FastTokens");

    public static string WeeklyQuotaHistoryTitle => Resource("QuotaHistory");

    public static string WeeklyQuotaHistoryNote => Text(
        "按全部本地历史估算，不受统计范围影响。每周期取最高已用百分比后相加；重置时间相差 1 分钟以内合并。缺失记录未计入。",
        "Estimate from all local history, independent of the range selector. Adds each cycle's highest recorded usage; reset times within 1 minute are merged. Missing records are not included.");

    public static string FormatWeeklyQuotaTotal(WeeklyQuotaHistory history) => history.HasData
        ? (history.TotalUsedPercent / 100).ToString("P1", LanguageSettingsService.CurrentCulture)
        : UnavailableShort;

    public static string FormatWeeklyQuotaDetail(WeeklyQuotaHistory history) => history.HasData
        ? string.Format(LanguageSettingsService.CurrentCulture,
            Text("折合 {0:N2} 份完整周额度 · {1:N0} 个周期\n记录：{2:d} — {3:d}",
                "Equivalent to {0:N2} full weekly allowances · {1:N0} cycles\nRecorded: {2:d} — {3:d}"),
            history.EquivalentWeeks, history.CycleCount, history.FirstObservedAt?.ToLocalTime(), history.LastObservedAt?.ToLocalTime())
        : Text("暂无周额度历史记录", "No weekly quota history recorded");

    public static string FastModeNote => Text(
        "按所选时间范围和请求时的模式统计。缺少或未明确指定模式的记录归为未知；不代表实际结算用量。",
        "Uses the selected range and requested mode. Missing or unspecified modes are unknown; this is not billed usage.");

    public static string FormatFastModeShare(TokenUsageSnapshot snapshot)
    {
        string percent = snapshot.CodexModeTotalTokens == 0
            ? "—"
            : (snapshot.FastModePercent / 100).ToString("P1", LanguageSettingsService.CurrentCulture);
        return percent;
    }

    public static string FormatModeBreakdown(TokenUsageSnapshot snapshot) => Text(
        $"普通模式 {FormatTokenCount(snapshot.StandardModeTokens.Total)} / 模式未知 {FormatTokenCount(snapshot.UnknownModeTokens.Total)}",
        $"Standard {FormatTokenCount(snapshot.StandardModeTokens.Total)} / Unknown mode {FormatTokenCount(snapshot.UnknownModeTokens.Total)}");

    public static string OpenSettingsAutomationName => Text("打开设置", "Open settings");

    public static string Exit => Text("退出", "Exit");

    public static string Close => Text("关闭", "Close");

    public static string Status => Text("状态", "Status");

    public static string Remaining => Text("剩余", "Remaining");

    public static string FiveHourLimit => Text("5 小时限额", "5h limit");

    public static string WeeklyLimit => Text("每周限额", "Weekly limit");

    public static string ShortWeeklyLimit => Text("每周", "Week");

    public static string TaskbarFiveHourLabel => Text("5h", "5h");

    public static string TaskbarWeeklyLabel => Text("周", "7d");

    // Taskbar row names, drawn only when the app icon cannot be read from the installed app.
    public static string TaskbarCodexLabel => "Codex";

    public static string TaskbarClaudeLabel => "Claude";

    // Output tokens per second of the latest responses.
    public static string FormatTaskbarSpeed(double tokensPerSecond) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0} t/s", tokensPerSecond);

    // Tooltip of the taskbar mod: a line per client, then the speeds and a hint at the mouse actions.
    public static string TaskbarTooltipFiveHour => Text("5 小时", "5h");

    public static string TaskbarTooltipWeekly => Text("每周", "Weekly");

    public static string FormatTaskbarTooltipWindow(string window, string percent, string? reset) => reset is null
        ? Text($"{window} 剩 {percent}", $"{window} {percent} left")
        : Text($"{window} 剩 {percent}（{reset} 重置）", $"{window} {percent} left (resets {reset})");

    public static string FormatTaskbarTooltipSpeed(string client, string speed) =>
        Text($"{client} 正在输出 {speed}", $"{client} answering at {speed}");

    public static string TaskbarTooltipStale => Text("数据已过期，正在等待刷新", "Data is stale, waiting for a refresh");

    public static string TaskbarTooltipHint => Text("单击查看详情 · 双击打开主窗口 · 右键菜单", "Click for details · double-click to open · right-click for menu");

    public static string Used => Text("已用", "Used");

    public static string Reset => Text("重置", "Reset");

    public static string LastUpdated => Text("最后更新", "Last updated");

    public static string Refreshing => Text("正在刷新...", "Refreshing...");

    public static string Idle => Text("空闲", "Idle");

    public static string TokenMeter => Text("Token 计量", "Token Meter");

    public static string TokenOverview => Text("概览", "Overview");

    public static string TokenDiagnostics => Text("诊断", "Diagnostics");

    public static string TokenRange => Text("统计范围", "Range");

    public static string TokenRangeToday => Text("今天", "Today");

    public static string TokenRangeLast7Days => Text("7 天", "7 days");

    public static string TokenRangeCurrentMonth => Text("本月", "Month");

    public static string TokenRangeAllHistory => Text("全部历史", "All history");

    public static string TotalTokens => Text("总 tokens", "Total tokens");

    public static string FiveHourWindowTokens => Text("当前 5 小时窗口", "Current 5h window");

    public static string FiveHourWindowUnavailable => Text("等待 5 小时重置时间", "Waiting for 5h reset time");

    public static string WeeklyWindowTokens => Text("当前周限额周期", "Current weekly window");

    public static string WeeklyWindowUnavailable => Text("等待每周重置时间", "Waiting for weekly reset time");

    public static string RecentFifteenMinuteTokens => Text("最近 15 分钟", "Last 15 minutes");

    public static string RecentHourTokens => Text("最近 1 小时", "Last hour");

    public static string TokenCost => Text("估算成本", "Estimated cost");

    public static string TokenBreakdown => Text("拆分", "Breakdown");

    public static string TokenBreakdownChart => Text("Token 拆分图", "Token breakdown");

    public static string RecentHourTrend => Text("最近 1 小时趋势", "Last hour trend");

    public static string WeeklyWindowTrend => Text("周限额周期趋势", "Weekly window trend");

    public static string ProjectUsageChart => Text("项目用量排行", "Project usage");

    public static string SessionUsageChart => Text("线程用量排行", "Session usage");

    public static string ModelUsageChart => Text("模型用量排行", "Model usage");

    public static string ClientUsageChart => Text("客户端用量", "Client usage");

    public static string UnavailableShort => "—";

    public static string InputTokens => Text("输入", "Input");

    public static string OutputTokens => Text("输出", "Output");

    public static string CacheReadTokens => Text("缓存读", "Cache read");

    public static string CacheWriteTokens => Text("缓存写", "Cache write");

    public static string ReasoningTokens => Text("推理", "Reasoning");

    public static string TokenReliability => Text("读数可靠性", "Reliability");

    public static string TokenWorkspaces => Text("项目", "Projects");

    public static string TokenSessions => Text("线程", "Sessions");

    public static string TokenClients => Text("客户端", "Clients");

    public static string TokenModels => Text("模型明细", "Models");

    public static string TokenClient => Text("客户端", "Client");

    public static string TokenModel => Text("模型", "Model");

    public static string TokenProvider => Text("Provider", "Provider");

    public static string TokenMessages => Text("消息", "Messages");

    public static string TokenUnknownCost => Text("部分成本不可用", "Some cost unavailable");

    public static string TokenPricing => Text("价格数据", "Pricing");

    public static string TokenFiles => Text("扫描文件", "Files scanned");

    public static string TokenRefreshState => Text("Token 刷新", "Token refresh");

    public static string StartWithWindows => Text("开机启动", "Start with Windows");

    public static string RefreshIntervalOneMinute => Text("刷新间隔：用量页面 5 分钟，token 日志 1 分钟", "Refresh interval: usage page 5 minutes, token logs 1 minute");

    public static string WebViewData => Text("WebView2 数据", "WebView2 data");

    public static string NoCredentialFiles => Text(
        "本程序不读取 Codex 认证文件或私有 ChatGPT 网络 API；只有在设置中开启「显示 Claude 官方限额」后，才会读取 Claude Code 登录令牌查询限额。",
        "The app does not read Codex auth files or private ChatGPT network APIs. Only when \"Show Claude plan limits\" is turned on does it read the Claude Code sign-in token to query limits.");

    public static string Language => Text("语言", "Language");

    public static string FollowSystemLanguage => Text("跟随系统语言", "Follow system language");

    public static string English => Text("英文", "English");

    public static string SimplifiedChinese => Text("简体中文", "Simplified Chinese");

    public static string TaskbarFontSize => Text("任务栏字体大小", "Taskbar font size");

    public static string FontSizeValue(double value)
    {
        return Text($"{value:0.#} 像素", $"{value:0.#} px");
    }

    public static string UsageLoaded => Text("用量已加载", "Usage loaded");

    public static string LoginRequired => Text("需要登录", "Login required");

    public static string LimitReached => Text("已达到限额", "Limit reached");

    public static string LoginUnsupported => Text("不支持登录", "Login unsupported");

    public static string LoginUnsupportedInEmbeddedBrowser => Text("嵌入式浏览器不支持登录", "Login unsupported in embedded browser");

    public static string UsageUnavailable => Text("用量不可用", "Usage unavailable");

    public static string TokenUsageUnavailable => Text("Token 计量不可用", "Token usage unavailable");

    public static string TokenUsageLoaded => Text("Token 计量已加载", "Token usage loaded");

    public static string NoTokenUsageDetected => Text("未检测到 token 用量", "No token usage detected");

    public static string NotRefreshedYet => Text("尚未刷新", "Not refreshed yet");

    public static string NoRemainingUsageDetected => Text("未检测到剩余用量", "No remaining usage detected");

    public static string NoFiveHourLimitDetected => Text("未检测到 5 小时限额", "No 5h limit detected");

    public static string NoWeeklyLimitDetected => Text("未检测到每周限额", "No weekly limit detected");

    public static string NoUsedUsageDetected => Text("未检测到已用用量", "No used usage detected");

    public static string NoResetTimeDetected => Text("未检测到重置时间", "No reset time detected");

    public static string OpenAppToSignIn => Text("打开 Codex Usage Tray 登录", "Open Codex Usage Tray to sign in");

    public static string Updated(DateTimeOffset capturedAt)
    {
        return string.Format(LanguageSettingsService.CurrentCulture, Text("更新于 {0:g}", "Updated {0:g}"), capturedAt.ToLocalTime());
    }

    public static string StatusText(UsageStatus status)
    {
        return status switch
        {
            UsageStatus.Available => UsageLoaded,
            UsageStatus.LoginRequired => LoginRequired,
            UsageStatus.LimitReached => LimitReached,
            UsageStatus.Unsupported => LoginUnsupported,
            _ => UsageUnavailable,
        };
    }

    public static string FormatRemainingPercent(int percent)
    {
        return Text($"{percent}% 剩余", $"{percent}% remaining");
    }

    public static string FormatCompactPercent(int percent)
    {
        return $"{percent}%";
    }

    public static string FormatTokenCount(long tokens)
    {
        if (LanguageSettingsService.CurrentLanguage == AppLanguage.ChineseSimplified)
        {
            return FormatChineseTokenCount(tokens);
        }

        return FormatCount(tokens);
    }

    public static string FormatCount(long count)
    {
        return string.Format(LanguageSettingsService.CurrentCulture, "{0:N0}", count);
    }

    public static string FormatTokenWindow(DateTimeOffset start, DateTimeOffset end, int messageCount)
    {
        return string.Format(
            LanguageSettingsService.CurrentCulture,
            Text("{0:t} - {1:t}，{2} 条记录", "{0:t} - {1:t}, {2} records"),
            start.ToLocalTime(),
            end.ToLocalTime(),
            FormatCount(messageCount));
    }

    public static string FormatTokenRecordCount(int messageCount)
    {
        return Text($"{FormatCount(messageCount)} 条记录", $"{FormatCount(messageCount)} records");
    }

    public static string FormatSessionCount(int sessionCount)
    {
        return Text($"{FormatCount(sessionCount)} 个线程", $"{FormatCount(sessionCount)} sessions");
    }

    public static string FormatLatestActivity(DateTimeOffset latestActivity)
    {
        return string.Format(LanguageSettingsService.CurrentCulture, Text("最新 {0:g}", "Latest {0:g}"), latestActivity.ToLocalTime());
    }

    public static string FormatReliability(
        UsageSnapshot usageSnapshot,
        TokenUsageSnapshot tokenSnapshot)
    {
        string resetWindows = Text(
            $"重置窗口：5h {FormatDetected(tokenSnapshot.HasFiveHourWindow)} / 周 {FormatDetected(tokenSnapshot.HasWeeklyWindow)}",
            $"Reset windows: 5h {FormatDetected(tokenSnapshot.HasFiveHourWindow)} / week {FormatDetected(tokenSnapshot.HasWeeklyWindow)}");
        string activeSession = tokenSnapshot.HasActiveCodexSession
            ? Text("当前会话：已读到", "Active session: detected")
            : Text("当前会话：未读到", "Active session: not detected");
        string latest = tokenSnapshot.LatestCodexEntryAt is null
            ? Text("最新 token：无", "Latest token: none")
            : string.Format(LanguageSettingsService.CurrentCulture, Text("最新 token：{0:g}", "Latest token: {0:g}"), tokenSnapshot.LatestCodexEntryAt.Value.ToLocalTime());

        return string.Join(
            Environment.NewLine,
            string.Format(LanguageSettingsService.CurrentCulture, Text("官方页面：{0:g}", "Usage page: {0:g}"), usageSnapshot.CapturedAt.ToLocalTime()),
            resetWindows,
            Text(
                $"本地日志：{FormatTokenFiles(tokenSnapshot.ScannedFileCount, tokenSnapshot.FailedFileCount)}",
                $"Local logs: {FormatTokenFiles(tokenSnapshot.ScannedFileCount, tokenSnapshot.FailedFileCount)}"),
            activeSession,
            latest);
    }

    public static string FormatUsdCost(decimal? cost)
    {
        return cost is null
            ? Text("不可用", "Unavailable")
            : string.Format(LanguageSettingsService.CurrentCulture, "${0:N4}", cost.Value);
    }

    public static string FormatTokenBreakdown(TokenBreakdown tokens)
    {
        return Text(
            $"输入 {FormatTokenCount(tokens.Input)} / 输出 {FormatTokenCount(tokens.Output)} / 缓存读 {FormatTokenCount(tokens.CacheRead)} / 缓存写 {FormatTokenCount(tokens.CacheWrite)} / 推理 {FormatTokenCount(tokens.Reasoning)}",
            $"In {FormatTokenCount(tokens.Input)} / Out {FormatTokenCount(tokens.Output)} / Cache read {FormatTokenCount(tokens.CacheRead)} / Cache write {FormatTokenCount(tokens.CacheWrite)} / Reasoning {FormatTokenCount(tokens.Reasoning)}");
    }

    public static string FormatTokenFiles(int scanned, int failed)
    {
        return failed <= 0
            ? Text($"{scanned} 个文件", $"{scanned} files")
            : Text($"{scanned} 个文件，{failed} 个失败", $"{scanned} files, {failed} failed");
    }

    public static string FormatUnknownCost(int count)
    {
        return count <= 0
            ? string.Empty
            : Text($"{count} 条记录成本不可用", $"{count} entries without pricing");
    }

    public static string TokenRangeText(TokenUsageRange range)
    {
        return range switch
        {
            TokenUsageRange.Today => TokenRangeToday,
            TokenUsageRange.Last7Days => TokenRangeLast7Days,
            TokenUsageRange.CurrentMonth => TokenRangeCurrentMonth,
            TokenUsageRange.Custom => Resource("Custom"),
            _ => TokenRangeAllHistory,
        };
    }

    public static string LocalizeKnownPageText(string value)
    {
        return value switch
        {
            "Not refreshed yet" => NotRefreshedYet,
            "Usage unavailable" => UsageUnavailable,
            "Login required" => LoginRequired,
            "Login unsupported" => LoginUnsupported,
            "Usage page changed" => UsageUnavailable,
            _ => value,
        };
    }

    private static string Text(string zh, string en)
    {
        return LanguageSettingsService.CurrentLanguage == AppLanguage.ChineseSimplified ? zh : en;
    }

    private static string FormatDetected(bool detected)
    {
        return Text(detected ? "已识别" : "缺失", detected ? "detected" : "missing");
    }

    private static string FormatChineseTokenCount(long tokens)
    {
        long absoluteTokens = Math.Abs(tokens);
        if (absoluteTokens >= 100_000_000)
        {
            return $"{FormatCompactUnit(tokens / 100_000_000m)}亿";
        }

        if (absoluteTokens >= 10_000)
        {
            return $"{FormatCompactUnit(tokens / 10_000m)}万";
        }

        return FormatCount(tokens);
    }

    private static string FormatCompactUnit(decimal value)
    {
        return value.ToString("0.##", LanguageSettingsService.CurrentCulture);
    }
}
