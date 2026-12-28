using PaperEdge.Core;
using Xunit;

namespace PaperEdge.Core.Tests;

public class QuickAddParserTests
{
    private static readonly DateTimeOffset Now = TestTime.Now; // Monday 2026-12-21 10:00 +08:00

    private static DateOnly D(int year, int month, int day) => new(year, month, day);
    private static TimeOnly T(int hour, int minute) => new(hour, minute);

    [Fact]
    public void Parse_PlainText_KeepsTitleAndDefaults()
    {
        var result = QuickAddParser.Parse("整理压测脚本", Now);

        Assert.Equal("整理压测脚本", result.Title);
        Assert.True(result.HasTitle);
        Assert.Equal(Priority.None, result.Priority);
        Assert.Null(result.DueDate);
        Assert.Null(result.DueTime);
        Assert.Null(result.ProjectName);
    }

    [Fact]
    public void Parse_EmptyOrWhitespace_ReturnsEmptyTitle()
    {
        Assert.False(QuickAddParser.Parse("   ", Now).HasTitle);
        Assert.False(QuickAddParser.Parse(null, Now).HasTitle);
    }

    [Fact]
    public void Parse_ProjectPriorityAndDate()
    {
        var result = QuickAddParser.Parse("修复登录超时 #项目A !p1 @明天", Now);

        Assert.Equal("修复登录超时", result.Title);
        Assert.Equal(Priority.P1, result.Priority);
        Assert.Equal(D(2026, 12, 22), result.DueDate);
        Assert.Null(result.DueTime);
        Assert.Equal("项目A", result.ProjectName);
    }

    [Fact]
    public void Parse_NumberShorthandAndAttachedTime()
    {
        var result = QuickAddParser.Parse("写周报 !0 @明天18:30", Now);

        Assert.Equal("写周报", result.Title);
        Assert.Equal(Priority.P0, result.Priority);
        Assert.Equal(D(2026, 12, 22), result.DueDate);
        Assert.Equal(T(18, 30), result.DueTime);
    }

    [Fact]
    public void Parse_ChineseTimeSuffix()
    {
        var result = QuickAddParser.Parse("评审接口 @明天9点30分", Now);

        Assert.Equal(D(2026, 12, 22), result.DueDate);
        Assert.Equal(T(9, 30), result.DueTime);
    }

    [Fact]
    public void Parse_StandaloneTime_WithoutDateMeansToday()
    {
        var result = QuickAddParser.Parse("站会 @14:05", Now);

        Assert.Equal(D(2026, 12, 21), result.DueDate);
        Assert.Equal(T(14, 5), result.DueTime);
        Assert.Equal("站会", result.Title);
    }

    [Fact]
    public void Parse_StandaloneTime_AppliesToDateTokenInEitherOrder()
    {
        var dateFirst = QuickAddParser.Parse("评审 @明天 @14:00", Now);
        var timeFirst = QuickAddParser.Parse("评审 @14:00 @明天", Now);

        Assert.Equal(D(2026, 12, 22), dateFirst.DueDate);
        Assert.Equal(T(14, 0), dateFirst.DueTime);
        Assert.Equal("评审", dateFirst.Title);
        Assert.Equal(D(2026, 12, 22), timeFirst.DueDate);
        Assert.Equal(T(14, 0), timeFirst.DueTime);
        Assert.Equal("评审", timeFirst.Title);
    }

    [Fact]
    public void Parse_RelativeDays()
    {
        Assert.Equal(D(2026, 12, 21), QuickAddParser.Parse("a @今天", Now).DueDate);
        Assert.Equal(D(2026, 12, 22), QuickAddParser.Parse("a @明天", Now).DueDate);
        Assert.Equal(D(2026, 12, 23), QuickAddParser.Parse("a @后天", Now).DueDate);
        Assert.Equal(D(2026, 12, 24), QuickAddParser.Parse("a @大后天", Now).DueDate);
    }

    [Theory]
    [InlineData("周一", 2026, 12, 21)]
    [InlineData("周二", 2026, 12, 22)]
    [InlineData("周三", 2026, 12, 23)]
    [InlineData("周日", 2026, 12, 27)]
    [InlineData("周天", 2026, 12, 27)]
    [InlineData("下周一", 2026, 12, 28)]
    [InlineData("下周三", 2026, 12, 30)]
    [InlineData("下周日", 2027, 1, 3)]
    [InlineData("星期三", 2026, 12, 23)]
    public void Parse_WeekdayNames(string token, int year, int month, int day)
    {
        var result = QuickAddParser.Parse($"任务 @{token}", Now);
        Assert.Equal(D(year, month, day), result.DueDate);
        Assert.Equal("任务", result.Title);
    }

    [Fact]
    public void Parse_NextWeekFromSunday_Works()
    {
        // 2026-12-27 is a Sunday; next Monday is 2026-12-28.
        var sunday = new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.FromHours(8));
        var result = QuickAddParser.Parse("a @下周一 @周二", sunday);
        // Last date token wins, but the time parsed from the first token is irrelevant here.
        Assert.Equal(D(2026, 12, 29), result.DueDate);
        Assert.Equal("a", result.Title);
    }

    [Fact]
    public void Parse_ExplicitDates_RollShortDatesForwardWhenPast()
    {
        Assert.Equal(D(2026, 12, 25), QuickAddParser.Parse("a @12-25", Now).DueDate);
        Assert.Equal(D(2026, 12, 25), QuickAddParser.Parse("a @12/25", Now).DueDate);
        Assert.Equal(D(2027, 12, 20), QuickAddParser.Parse("a @12-20", Now).DueDate);
        Assert.Equal(D(2027, 1, 5), QuickAddParser.Parse("a @2027-01-05", Now).DueDate);
        Assert.Equal(D(2026, 12, 21), QuickAddParser.Parse("a @2026-12-21", Now).DueDate);
    }

    [Fact]
    public void Parse_AttachedTimeWithNumericDate()
    {
        var result = QuickAddParser.Parse("a @12-25 @09:30 @12-2518:00", Now);
        // Each recognised token is consumed; the last date-bearing token carries its own time.
        Assert.Equal(D(2026, 12, 25), result.DueDate);
        Assert.Equal(T(18, 0), result.DueTime);
        Assert.Equal("a", result.Title);
    }

    [Fact]
    public void Parse_InvalidTokens_StayInTitle()
    {
        var invalidTime = QuickAddParser.Parse("写周报 @明天25:00", Now);
        Assert.Null(invalidTime.DueDate);
        Assert.Equal("写周报 @明天25:00", invalidTime.Title);

        var invalidDate = QuickAddParser.Parse("任务 @不是日期", Now);
        Assert.Null(invalidDate.DueDate);
        Assert.Equal("任务 @不是日期", invalidDate.Title);

        var invalidPriority = QuickAddParser.Parse("任务 !p4", Now);
        Assert.Equal(Priority.None, invalidPriority.Priority);
        Assert.Equal("任务 !p4", invalidPriority.Title);
    }

    [Fact]
    public void Parse_MarkersRequireWhitespaceBoundary()
    {
        var result = QuickAddParser.Parse("学习C# 写周报#项目A", Now);
        Assert.Equal("学习C# 写周报#项目A", result.Title);
        Assert.Null(result.ProjectName);
        Assert.Null(result.DueDate);
    }

    [Fact]
    public void Parse_TrailingPunctuationOnTokens()
    {
        var result = QuickAddParser.Parse("交付 #项目A， !P2。 @明天，", Now);

        Assert.Equal("交付", result.Title);
        Assert.Equal("项目A", result.ProjectName);
        Assert.Equal(Priority.P2, result.Priority);
        Assert.Equal(D(2026, 12, 22), result.DueDate);
    }

    [Fact]
    public void Parse_MultipleMarkers_LastProjectAndDateWin()
    {
        var result = QuickAddParser.Parse("任务 #项目A #项目B @明天 @周五", Now);

        Assert.Equal("任务", result.Title);
        Assert.Equal("项目B", result.ProjectName);
        Assert.Equal(D(2026, 12, 25), result.DueDate);
    }

    [Fact]
    public void Parse_OnlyMarkers_ProducesEmptyTitleButKeepsValues()
    {
        var result = QuickAddParser.Parse("#项目A !p3 @明天", Now);

        Assert.False(result.HasTitle);
        Assert.Equal("项目A", result.ProjectName);
        Assert.Equal(Priority.P3, result.Priority);
        Assert.Equal(D(2026, 12, 22), result.DueDate);
    }

    [Fact]
    public void Parse_EnglishRelativeDays()
    {
        var result = QuickAddParser.Parse("task @tomorrow", Now);
        Assert.Equal(D(2026, 12, 22), result.DueDate);
        Assert.Equal("task", result.Title);
    }

    [Fact]
    public void Parse_TimeOnlyWithExistingDate_KeepsDate()
    {
        var result = QuickAddParser.Parse("任务 @明天 @18:00", Now);
        Assert.Equal(D(2026, 12, 22), result.DueDate);
        Assert.Equal(T(18, 0), result.DueTime);
        Assert.Equal("任务", result.Title);
    }
}
