using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;
using CodexUsageTray.ViewModels;

namespace CodexUsageTray.Tests.ViewModels;

[TestClass]
public sealed class MainViewModelTests
{
    [TestMethod]
    public void ApplyTokenSnapshot_ModeUsageChanged_UpdatesValuesAndNotifications()
    {
        MainViewModel viewModel = new();
        List<string?> changed = [];
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        TokenUsageSnapshot snapshot = TokenUsageSnapshot.Empty(DateTimeOffset.Now, TokenUsageRange.Today) with
        {
            FastModeTokens = new TokenBreakdown(40, 10, 0, 0, 0),
            UnknownModeTokens = new TokenBreakdown(50, 0, 0, 0, 0),
        };
        viewModel.ApplyTokenSnapshot(snapshot);
        Assert.AreEqual(AppText.FormatTokenCount(50), viewModel.TokenFastModeText);
        Assert.AreEqual(50d, viewModel.TokenFastModePercent);
        Assert.AreEqual(AppText.FormatFastModeShare(snapshot), viewModel.TokenFastModeShareText);
        Assert.AreEqual(AppText.FormatModeBreakdown(snapshot), viewModel.TokenModeBreakdownText);
        CollectionAssert.Contains(changed, nameof(MainViewModel.TokenFastModeText));
        CollectionAssert.Contains(changed, nameof(MainViewModel.TokenFastModeShareText));
        CollectionAssert.Contains(changed, nameof(MainViewModel.TokenModeBreakdownText));
        CollectionAssert.Contains(changed, nameof(MainViewModel.TokenFastModePercent));
    }

    [TestMethod]
    public void IsTokenRefreshing_WhileLoading_ShowsRefreshStateAndNotifiesStatus()
    {
        MainViewModel viewModel = new();
        List<string?> changedProperties = [];
        viewModel.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        viewModel.IsTokenRefreshing = true;
        Assert.AreEqual(AppText.Refreshing, viewModel.TokenStatusText);
        CollectionAssert.Contains(changedProperties, nameof(MainViewModel.TokenStatusText));

        viewModel.IsTokenRefreshing = false;
        Assert.AreNotEqual(AppText.Refreshing, viewModel.TokenStatusText);
    }

    [TestMethod]
    public void ApplySnapshot_WhenOnlyWeeklyQuotaExists_LeavesFiveHourRingUnavailable()
    {
        MainViewModel viewModel = new();
        viewModel.ApplySnapshot(new UsageSnapshot("69% remaining", "", "", 69, DateTimeOffset.Now, UsageStatus.Available)
        {
            WeeklyLimit = new UsageLimitSnapshot("Weekly", 69, ""),
        });

        Assert.AreEqual(0d, viewModel.FiveHourRemainingPercentValue);
        Assert.AreEqual(AppText.UnavailableShort, viewModel.FiveHourRemainingPercentText);
        Assert.AreEqual(69d, viewModel.WeeklyRemainingPercentValue);
        Assert.AreEqual(AppText.FormatCompactPercent(69), viewModel.WeeklyRemainingPercentText);
    }

    [TestMethod]
    public void ApplySnapshot_WhenBothQuotasExist_RingsUseTheirOwnPercentages()
    {
        MainViewModel viewModel = new();
        viewModel.ApplySnapshot(new UsageSnapshot("69% remaining", "", "", 69, DateTimeOffset.Now, UsageStatus.Available)
        {
            FiveHourLimit = new UsageLimitSnapshot("5 hour", 92, ""),
            WeeklyLimit = new UsageLimitSnapshot("Weekly", 69, ""),
        });

        Assert.AreEqual(92d, viewModel.FiveHourRemainingPercentValue);
        Assert.AreEqual(AppText.FormatCompactPercent(92), viewModel.FiveHourRemainingPercentText);
        Assert.AreEqual(69d, viewModel.WeeklyRemainingPercentValue);
    }

    [TestMethod]
    public void LimitBars_WithoutAnyData_StillListCodexAndClaude()
    {
        MainViewModel viewModel = new();
        viewModel.ApplyClaudeLimits(null);

        CollectionAssert.AreEqual(
            new[] { AppText.PanelLimitLabel(300, null), AppText.PanelClaudeOfficialLabel },
            viewModel.LimitBars.Select(bar => bar.Label).ToArray());
        Assert.AreEqual(AppText.PanelClaudeLimitsOff, viewModel.LimitBars[1].Detail);

        viewModel.ClaudeLimitsEnabled = true;
        Assert.AreEqual(AppText.PanelClaudeLimitsLoading, viewModel.LimitBars[1].Detail);
    }

    [TestMethod]
    public void ClaudeLoginNeeded_OnlyForSignInErrorsWithTheOptInOn()
    {
        MainViewModel viewModel = new();
        viewModel.ApplyClaudeLimits(ClaudeLimitsSnapshot.Failure("LoginRequired"));
        Assert.IsFalse(viewModel.ClaudeLoginNeeded);

        viewModel.ClaudeLimitsEnabled = true;
        Assert.IsTrue(viewModel.ClaudeLoginNeeded);
        viewModel.ApplyClaudeLimits(ClaudeLimitsSnapshot.Failure("NetworkError"));
        Assert.IsFalse(viewModel.ClaudeLoginNeeded);
        viewModel.ApplyClaudeLimits(ClaudeLimitsSnapshot.Failure("NotSignedIn"));
        Assert.IsTrue(viewModel.ClaudeLoginNeeded);
        Assert.IsTrue(viewModel.LimitBars.Single(bar => bar.Label == AppText.PanelClaudeOfficialLabel).HasLogin);
    }

    [TestMethod]
    public void LimitBars_WithOfficialClaudeLimits_ShowCodexThenClaudeBars()
    {
        MainViewModel viewModel = new();
        viewModel.ApplySnapshot(new UsageSnapshot("69% remaining", "", "", 69, DateTimeOffset.Now, UsageStatus.Available)
        {
            FiveHourLimit = new UsageLimitSnapshot("5 hour", 92, ""),
            WeeklyLimit = new UsageLimitSnapshot("Weekly", 69, ""),
        });
        viewModel.ApplyClaudeLimits(new ClaudeLimitsSnapshot(
            [new ClaudeLimit("five_hour", null, 40, null, 300), new ClaudeLimit("seven_day", null, 15, null, 10080)], null, DateTimeOffset.Now));

        CollectionAssert.AreEqual(
            new[] { AppText.PanelLimitLabel(300, null), AppText.PanelLimitLabel(10080, null), AppText.PanelClaudeLimitLabel(300, null), AppText.PanelClaudeLimitLabel(10080, null) },
            viewModel.LimitBars.Select(bar => bar.Label).ToArray());
        Assert.IsTrue(viewModel.LimitBars.All(bar => bar.HasBar));
        Assert.AreEqual("40%", viewModel.LimitBars[2].PercentText);
    }
}
