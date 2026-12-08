using CodexUsageTray.Core.Models;
using CodexUsageTray.Core.Services;

namespace CodexUsageTray.Tests.Services;

[TestClass]
public sealed class UsageResetTimeFormatterTests
{
    [TestMethod]
    [DataRow("重置时间： 25:99")]
    [DataRow("重置时间： 2026年2月30日 12:39")]
    [DataRow("Resets at 13:30 PM")]
    [DataRow("Resets September 99 at 7:39 AM")]
    [DataRow("Resets in 99999999999999999999999 days")]
    public void TryGetResetTime_WithInvalidText_ReturnsFalse(string text)
    {
        Assert.IsFalse(UsageResetTimeFormatter.TryGetResetTime(new("5h", 80, text), DateTimeOffset.Now, out _));
    }

    [TestMethod]
    [DataRow("Resets at 9:00 PM", 0, 21, 0)]
    [DataRow("Resets tomorrow at 9:00 AM", 1, 9, 0)]
    [DataRow("Resets at 12:00 AM", 1, 0, 0)]
    [DataRow("Resets in 2 hours 30 minutes", 0, 12, 30)]
    [DataRow("Resets in 2h 30m", 0, 12, 30)]
    public void TryGetResetTime_WithEnglishText_ResolvesTime(string text, int dayOffset, int hour, int minute)
    {
        DateTime captured = new(2026, 9, 7, 10, 0, 0, DateTimeKind.Local);
        DateTime expected = captured.Date.AddDays(dayOffset).AddHours(hour).AddMinutes(minute);

        bool found = UsageResetTimeFormatter.TryGetResetTime(new("5h", 80, text), new DateTimeOffset(captured), out DateTimeOffset reset);

        Assert.IsTrue(found);
        Assert.AreEqual(new DateTimeOffset(expected), reset);
    }

    [TestMethod]
    public void TryGetResetTime_WithUndatedEnglishDate_UsesCaptureYearAndRollsOver()
    {
        DateTime captured = new(2026, 12, 31, 10, 0, 0, DateTimeKind.Local);

        bool found = UsageResetTimeFormatter.TryGetResetTime(new("Week", 80, "Resets January 2 at 7:39 AM"), new DateTimeOffset(captured), out DateTimeOffset reset);

        Assert.IsTrue(found);
        Assert.AreEqual(new DateTimeOffset(new DateTime(2027, 1, 2, 7, 39, 0, DateTimeKind.Local)), reset);
    }

    [TestMethod]
    public void TryGetResetTime_AcrossDaylightSavingChange_UsesOffsetAtReset()
    {
        DateTime captured = new(2026, 10, 3, 12, 0, 0, DateTimeKind.Local);
        DateTime expected = new(2026, 10, 5, 12, 0, 0, DateTimeKind.Local);

        bool found = UsageResetTimeFormatter.TryGetResetTime(new("Week", 80, "Resets October 5, 2026 at 12:00 PM"), new DateTimeOffset(captured), out DateTimeOffset reset);

        Assert.IsTrue(found);
        Assert.AreEqual(new DateTimeOffset(expected), reset);
    }

    [TestMethod]
    public void FormatHoursUntilReset_WithSameDayReset_ReturnsCeilingHours()
    {
        UsageLimitSnapshot limit = new("5h", 74, "重置时间： 12:39");
        DateTimeOffset capturedAt = new(2026, 5, 31, 10, 42, 0, TimeSpan.FromHours(10));

        string text = UsageResetTimeFormatter.FormatHoursUntilReset(limit, capturedAt);

        Assert.AreEqual("2h", text);
    }

    [TestMethod]
    public void FormatHoursUntilReset_WithDatedReset_ReturnsCeilingHours()
    {
        UsageLimitSnapshot limit = new("Week", 95, "重置时间： 2026年6月7日 7:39");
        DateTimeOffset capturedAt = new(2026, 5, 31, 10, 42, 0, TimeSpan.FromHours(10));

        string text = UsageResetTimeFormatter.FormatHoursUntilReset(limit, capturedAt);

        Assert.AreEqual("165h", text);
    }

    [TestMethod]
    public void FormatHoursUntilReset_WhenUndatedTimeAlreadyPassed_UsesTomorrow()
    {
        UsageLimitSnapshot limit = new("5h", 74, "重置时间： 09:15");
        DateTimeOffset capturedAt = new(2026, 5, 31, 10, 42, 0, TimeSpan.FromHours(10));

        string text = UsageResetTimeFormatter.FormatHoursUntilReset(limit, capturedAt);

        Assert.AreEqual("23h", text);
    }

    [TestMethod]
    public void FormatHoursUntilReset_WhenMissingReset_ReturnsFallback()
    {
        UsageLimitSnapshot limit = new("5h", 74, string.Empty);

        string text = UsageResetTimeFormatter.FormatHoursUntilReset(limit, DateTimeOffset.UnixEpoch);

        Assert.AreEqual("--", text);
    }

    [TestMethod]
    public void TryGetFiveHourWindow_WithResetTime_ReturnsCurrentLimitWindow()
    {
        DateTimeOffset capturedAt = new(2026, 5, 31, 10, 42, 0, TimeSpan.FromHours(10));
        UsageSnapshot snapshot = new("84% remaining", string.Empty, string.Empty, 84, capturedAt, UsageStatus.Available)
        {
            FiveHourLimit = new UsageLimitSnapshot("5h", 84, "重置时间： 12:39"),
        };

        bool found = UsageResetTimeFormatter.TryGetFiveHourWindow(snapshot, out TokenUsageWindow window);

        Assert.IsTrue(found);
        Assert.AreEqual(new DateTimeOffset(2026, 5, 31, 7, 39, 0, TimeSpan.FromHours(10)), window.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 5, 31, 12, 39, 0, TimeSpan.FromHours(10)), window.End);
    }

    [TestMethod]
    public void TryGetWeeklyWindow_WithResetTime_ReturnsCurrentLimitWindow()
    {
        DateTimeOffset capturedAt = new(2026, 6, 1, 10, 42, 0, TimeSpan.FromHours(10));
        UsageSnapshot snapshot = new("94% remaining", string.Empty, string.Empty, 94, capturedAt, UsageStatus.Available)
        {
            WeeklyLimit = new UsageLimitSnapshot("Week", 94, "重置时间： 2026年6月7日 7:39"),
        };

        bool found = UsageResetTimeFormatter.TryGetWeeklyWindow(snapshot, out TokenUsageWindow window);

        Assert.IsTrue(found);
        Assert.AreEqual(new DateTimeOffset(2026, 5, 31, 7, 39, 0, TimeSpan.FromHours(10)), window.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 6, 7, 7, 39, 0, TimeSpan.FromHours(10)), window.End);
    }
}
