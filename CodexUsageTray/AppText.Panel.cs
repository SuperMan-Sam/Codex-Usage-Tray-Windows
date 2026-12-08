using CodexUsageTray.Core.Services;
using CodexUsageTray.Core.Services.TokenMeter;
using CodexUsageTray.Services;
using CodexUsageTray.ViewModels;

namespace CodexUsageTray;

internal static partial class AppText
{
    public static string PanelUsageTitle => Text("用量", "Usage");

    public static string PanelSessionTitle => Text("本会话", "This session");

    public static string PanelBreakdownTitle => Text("明细", "Breakdown");

    public static string PanelInsightTitle => Text("是什么在占用您的限额？", "What's using your limits?");

    public static string PanelTipTitle => Text("提示", "Tip");

    public static string PanelRangeTitle => Text("统计范围", "Selected range");

    public static string PanelCopy => Text("复制用量摘要", "Copy usage summary");

    public static string PanelCopied => Text("已复制", "Copied");

    public static string PanelAllClients => Text("全部", "All");

    public static string PanelAllProjects => Text("全部项目", "All projects");

    public static string PanelNoSession => Text("最近 7 天没有 Codex / Claude 会话", "No Codex / Claude session in the last 7 days");

    public static string PanelNoInsights => Text("该时间段内没有用量", "No usage in this period");

    public static string PanelCost => Text("费用", "Cost");

    public static string PanelDuration => Text("时长", "Duration");

    public static string PanelActive => Text("活跃", "Active");

    public static string PanelRequests => Text("请求", "Requests");

    public static string PanelCacheHit => Text("缓存命中", "Cache hit");

    public static string PanelPeakContext => Text("峰值上下文", "Peak context");

    public static string PanelWindow24Hours => Text("24 小时", "24 hours");

    public static string PanelWindow7Days => Text("7 天", "7 days");

    public static string PanelDetailsTab => Text("明细", "Details");

    public static string PanelLatestSession => Text("最新会话", "Latest session");

    public static string PanelSessionPicker => Text("选择会话", "Choose session");

    public static string PanelLimitMissing => Text("官方暂未返回", "Not reported");

    public static string PanelClaudeOfficialLabel => Text("Claude · 官方限额", "Claude · plan limits");

    public static string PanelClaudeLimitsOff => Text("未开启：在设置中打开", "Off: turn on in Settings");

    public static string PanelClaudeLimitsLoading => Text("获取中…", "Loading…");

    public static string PanelDrillDownTitle => Text("主要来自这些会话（点击查看）", "Mostly from these sessions (click to open)");

    public static string PanelDrillDownEmpty => Text("没有匹配的会话", "No matching sessions");

    public static string PanelGroupClickHint => Text("点击只看这个项目", "Click to focus on this project");

    public static string PanelDailyTitle => Text("每日用量", "Daily usage");

    public static string PanelDailyCost => Text("费用", "Cost");

    public static string PanelDailyTokens => Text("Token", "Tokens");

    public static string PanelDays(int days) => Text($"{days} 天", $"{days} days");

    public static string PanelOpenMainWindow => Text("打开主窗口", "Open main window");

    public static string ClaudeLimitsSetting => Text("显示 Claude 官方限额", "Show Claude plan limits");

    public static string ClaudeLimitsSettingDetail => Text(
        "读取本机 Claude Code 登录信息（~/.claude/.credentials.json 中的 claudeAiOauth.accessToken），仅发往 api.anthropic.com 查询限额；不保存、不记录。令牌过期时自动运行一次 claude 命令行（一句 Haiku 提问）让它续期。该接口未公开，可能随时失效。默认关闭。",
        "Reads the Claude Code sign-in (claudeAiOauth.accessToken in ~/.claude/.credentials.json) and sends it only to api.anthropic.com to query limits; never stored or logged. When the token has expired the Claude Code CLI is run once (a one-word Haiku prompt) so it renews it. The endpoint is undocumented and may stop working. Off by default.");

    public static string PanelClaudeLimitLabel(int windowMinutes, string? scope)
    {
        string window = windowMinutes == 300 ? Text("5 小时限额", "5-hour limit") : Text("每周限额", "Weekly limit");
        string allModels = Text("所有模型", "all models");
        return windowMinutes == 300 ? $"Claude · {window}" : $"Claude · {window} · {scope ?? allModels}";
    }

    public static string PanelClaudeLogin => Text("登录 Claude", "Sign in to Claude");

    public static string PanelClaudeLoginRunning => Text("请在弹出的窗口和浏览器中完成登录…", "Finish signing in in the console and browser…");

    public static string PanelClaudeLoginMissing => Text("未找到 claude 命令行", "Claude Code CLI not found");

    public static string PanelClaudeLoginHint => Text(
        "打开命令行窗口运行 claude auth login，在浏览器里登录 Claude 账号；完成后自动刷新限额。",
        "Opens a console running claude auth login to sign in with your Claude account in the browser; limits refresh when it finishes.");

    public static string PanelClaudeLimitError(string error) => error switch
    {
        "Expired" => Text("登录已过期，自动续期未成功", "Sign-in expired and could not be renewed"),
        "NotSignedIn" or "LoginRequired" => Text("Claude Code 需要重新登录", "Claude Code needs to sign in again"),
        "ParseError" => Text("接口格式已变化", "Response format changed"),
        _ => Text("暂时无法获取", "Unavailable right now"),
    };

    public static string FormatPanelWhen(DateTimeOffset value, DateTimeOffset now)
    {
        DateTimeOffset local = value.ToLocalTime();
        return local.Date == now.ToLocalTime().Date
            ? local.ToString("HH:mm", LanguageSettingsService.CurrentCulture)
            : local.ToString("M/d HH:mm", LanguageSettingsService.CurrentCulture);
    }

    public static string FormatPanelForecast(UsageForecast forecast, DateTimeOffset now)
    {
        if (forecast.ExhaustedAt is DateTimeOffset at)
        {
            string when = at - now < TimeSpan.FromHours(24) && at.ToLocalTime().Date == now.ToLocalTime().Date
                ? at.ToLocalTime().ToString("HH:mm", LanguageSettingsService.CurrentCulture)
                : at.ToLocalTime().ToString("ddd HH:mm", LanguageSettingsService.CurrentCulture);
            return at <= now
                ? Text("已用完", "Used up")
                : Text($"按当前速度约 {when} 用完", $"At this pace, runs out around {when}");
        }

        return Text($"按当前速度，重置前约用到 {forecast.PercentAtReset:0}%", $"At this pace, about {forecast.PercentAtReset:0}% by reset");
    }

    public static string PanelDailyTooltip(DateOnly day, string codex, string claude, int requests) =>
        Text($"{day:M月d日}\nCodex {codex}\nClaude {claude}\n{FormatCount(requests)} 次请求",
            $"{day:MMM d}\nCodex {codex}\nClaude {claude}\n{FormatCount(requests)} requests");

    public static string PanelDailySummary(int days, string codex, string claude) =>
        Text($"近 {days} 天 · Codex {codex} · Claude {claude} · 本机估算", $"Last {days} days · Codex {codex} · Claude {claude} · local estimate");

    public static string ClientName(string client) => client.ToLowerInvariant() switch
    {
        "codex" => "Codex",
        "claude" => "Claude",
        _ => client,
    };

    public static string PanelModelCount(int count) => Text($"{count} 个模型", $"{count} models");

    public static string PanelLimitLabel(int? windowMinutes, string? bucketName)
    {
        string window = windowMinutes switch
        {
            300 => Text("5 小时限额", "5-hour limit"),
            10080 => Text("每周限额", "Weekly limit"),
            int minutes when minutes % 1440 == 0 => Text($"{minutes / 1440} 天限额", $"{minutes / 1440}-day limit"),
            int minutes => Text($"{FormatPanelDuration(TimeSpan.FromMinutes(minutes))}限额", $"{FormatPanelDuration(TimeSpan.FromMinutes(minutes))} limit"),
            _ => Text("限额", "Limit"),
        };
        return $"Codex · {window}" + (string.IsNullOrWhiteSpace(bucketName) ? string.Empty : $" · {bucketName}");
    }

    public static string PanelClaudeWindowLabel(TimeSpan window) => window.TotalHours < 24
        ? Text($"Claude · 近 {window.TotalHours:0} 小时", $"Claude · last {window.TotalHours:0}h")
        : Text($"Claude · 近 {window.TotalDays:0} 天", $"Claude · last {window.TotalDays:0} days");

    public static string FormatPanelRequests(int count) => Text($"{FormatCount(count)} 次请求 · 本机估算", $"{FormatCount(count)} requests · local estimate");

    public static string FormatPanelReset(DateTimeOffset reset, DateTimeOffset now)
    {
        TimeSpan remaining = reset - now;
        if (remaining <= TimeSpan.Zero)
        {
            return Text("即将重置", "Resetting");
        }

        if (remaining < TimeSpan.FromHours(24))
        {
            return Text($"{FormatPanelDuration(remaining)}后重置", $"Resets in {FormatPanelDuration(remaining)}");
        }

        string when = reset.ToLocalTime().ToString("ddd HH:mm", LanguageSettingsService.CurrentCulture);
        return Text($"{when} 重置", $"Resets {when}");
    }

    public static string FormatPanelDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.FromMinutes(1))
        {
            return Text($"{Math.Max(0, (int)duration.TotalSeconds)} 秒", $"{Math.Max(0, (int)duration.TotalSeconds)}s");
        }

        int days = (int)duration.TotalDays;
        int hours = duration.Hours;
        int minutes = duration.Minutes;
        if (days > 0)
        {
            return Text($"{days} 天 {hours} 小时", $"{days}d {hours}h");
        }

        return hours > 0
            ? Text($"{hours} 小时 {minutes} 分钟", $"{hours}h {minutes}m")
            : Text($"{minutes} 分钟", $"{minutes}m");
    }

    public static string FormatPanelUsd(decimal? cost) => cost is null
        ? UnavailableShort
        : string.Format(LanguageSettingsService.CurrentCulture, cost.Value >= 1 || cost.Value == 0 ? "US${0:N2}" : "US${0:N4}", cost.Value);

    public static string PanelInsightNote(TimeSpan window, bool costWeighted)
    {
        string range = window.TotalHours <= 24 ? Text("过去 24 小时", "Last 24 hours") : Text("过去 7 天", "Last 7 days");
        string weight = costWeighted ? Text("按估算费用加权", "weighted by estimated cost") : Text("按 token 加权", "weighted by tokens");
        return Text($"{range} · {weight} · 近似值，指标有重叠 · 仅限本机日志", $"{range} · {weight} · approximate, metrics overlap · local logs only");
    }

    public static string PanelInsightLabel(UsageInsightKind kind) => kind switch
    {
        UsageInsightKind.LargeContext => Text("请求时上下文超过 150k", "Requests with context over 150k"),
        UsageInsightKind.Subagent => Text("来自子智能体", "From subagents"),
        UsageInsightKind.LongSession => Text("来自活跃 8 小时以上的会话", "From sessions active 8+ hours"),
        UsageInsightKind.FastMode => Text("Fast 模式请求", "Fast mode requests"),
        _ => kind.ToString(),
    };

    public static string PanelInsightHint(UsageInsightKind kind) => kind switch
    {
        UsageInsightKind.LargeContext => Text("每次请求都会带上整段上下文，上下文越长越贵，即使命中缓存也一样。",
            "Every request resends the whole context; longer context costs more even with caching."),
        UsageInsightKind.Subagent => Text("子智能体各自带一份上下文，并行越多消耗越快。",
            "Each subagent carries its own context, so parallel agents burn usage faster."),
        UsageInsightKind.LongSession => Text("首尾请求相隔 8 小时以上的会话，通常累积了大量上下文。",
            "Sessions spanning 8+ hours usually accumulate a lot of context."),
        UsageInsightKind.FastMode => Text("Codex Fast / priority 档位，消耗额度更快。",
            "Codex fast / priority tier uses limits faster."),
        _ => string.Empty,
    };

    public static string PanelTip(PanelTipKind kind) => kind switch
    {
        PanelTipKind.CodexLongContext => Text("会话越长，每次请求越贵，即使有缓存也是如此。任务进行中用 /compact 压缩上下文，切换任务时用 /new 开新会话。",
            "Longer sessions make every request cost more, even with caching. Use /compact mid-task and /new when switching tasks."),
        PanelTipKind.ClaudeLongContext => Text("会话越长，开销越大，即使有缓存也是如此。请在任务进行中用 /compact 压缩上下文，并在切换任务时用 /clear 开始新会话。",
            "Longer sessions cost more, even with caching. Use /compact mid-task and /clear when switching tasks."),
        PanelTipKind.Subagents => Text("大部分用量来自子智能体。简单的查找直接做，只在需要并行或隔离上下文时再派子智能体。",
            "Most usage comes from subagents. Do simple lookups directly and save subagents for parallel or isolated work."),
        PanelTipKind.LongSessions => Text("长时间不关的会话会一直累积上下文。一个任务做完就开新会话。",
            "Sessions left open keep accumulating context. Start a new session after each task."),
        PanelTipKind.FastMode => Text("Fast 模式占比较高，它消耗额度更快；不赶时间的任务可以换回普通模式。",
            "Fast mode is a large share and uses limits faster; switch back to standard when you're not in a hurry."),
        PanelTipKind.LowCache => Text("本会话缓存命中率偏低：频繁切换模型或改动早期上下文会让缓存失效。",
            "Cache hit rate is low: switching models or editing early context invalidates the cache."),
        _ => string.Empty,
    };
}
