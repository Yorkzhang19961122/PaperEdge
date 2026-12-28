using PaperEdge.Core;
using Xunit;

namespace PaperEdge.Core.Tests;

public class TaskRulesTests
{
    private static readonly DateTimeOffset Now = TestTime.Now; // Monday 2026-12-21 10:00 +08:00
    private static readonly DateOnly Today = new(2026, 12, 21);

    [Fact]
    public void Classify_PlacesTasksIntoExactlyOneGroup()
    {
        var yesterday = TestTime.Task("昨天到期", dueDate: Today.AddDays(-1));
        var earlierToday = TestTime.Task("今天已过时间", dueDate: Today, dueTime: new TimeOnly(9, 0));
        var todayOnly = TestTime.Task("今天只有日期", dueDate: Today);
        var laterToday = TestTime.Task("今天稍后", dueDate: Today, dueTime: new TimeOnly(14, 0));
        var starred = TestTime.Task("重点", starred: true);
        var unscheduled = TestTime.Task("未排期");
        var starredUnscheduled = TestTime.Task("重点未排期", starred: true);
        var tomorrow = TestTime.Task("明天", dueDate: Today.AddDays(1));
        var thisWeek = TestTime.Task("本周", dueDate: Today.AddDays(2));
        var sunday = TestTime.Task("本周日", dueDate: Today.AddDays(6));
        var later = TestTime.Task("更晚", dueDate: Today.AddDays(7));
        var starredFuture = TestTime.Task("重点之后", starred: true, dueDate: Today.AddDays(3));

        Assert.Equal(TaskGroup.Overdue, TaskRules.Classify(yesterday, Now));
        Assert.Equal(TaskGroup.Overdue, TaskRules.Classify(earlierToday, Now));
        Assert.Equal(TaskGroup.Today, TaskRules.Classify(todayOnly, Now));
        Assert.Equal(TaskGroup.Today, TaskRules.Classify(laterToday, Now));
        Assert.Equal(TaskGroup.Starred, TaskRules.Classify(starred, Now));
        Assert.Equal(TaskGroup.Unscheduled, TaskRules.Classify(unscheduled, Now));
        Assert.Equal(TaskGroup.Starred, TaskRules.Classify(starredUnscheduled, Now));
        Assert.Equal(TaskGroup.Tomorrow, TaskRules.Classify(tomorrow, Now));
        Assert.Equal(TaskGroup.ThisWeek, TaskRules.Classify(thisWeek, Now));
        Assert.Equal(TaskGroup.ThisWeek, TaskRules.Classify(sunday, Now));
        Assert.Equal(TaskGroup.Later, TaskRules.Classify(later, Now));
        Assert.Equal(TaskGroup.Starred, TaskRules.Classify(starredFuture, Now));
    }

    [Fact]
    public void Classify_UsesCalendarWeekBoundariesWhenTomorrowIsNextWeek()
    {
        // Sunday 2026-12-27: tomorrow is next Monday and still belongs to "明天"; Tuesday is "更晚".
        var sundayNow = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.FromHours(8));
        var monday = TestTime.Task("周一", dueDate: new DateOnly(2026, 12, 28));
        var tuesday = TestTime.Task("周二", dueDate: new DateOnly(2026, 12, 29));

        Assert.Equal(TaskGroup.Tomorrow, TaskRules.Classify(monday, sundayNow));
        Assert.Equal(TaskGroup.Later, TaskRules.Classify(tuesday, sundayNow));
    }

    [Fact]
    public void IsOverdue_UsesExactTimeOnlyWhenATimeIsSet()
    {
        var task = TestTime.Task("会议", dueDate: Today, dueTime: new TimeOnly(10, 0));

        Assert.False(TaskRules.IsOverdue(task, Now));
        Assert.True(TaskRules.IsOverdue(task, Now.AddSeconds(1)));
        Assert.False(TaskRules.IsOverdue(TestTime.Task("只有日期", dueDate: Today), Now.AddHours(13)));
        Assert.True(TaskRules.IsOverdue(TestTime.Task("明天变成昨天", dueDate: Today.AddDays(-1)), Now));
    }

    [Fact]
    public void BuildOpenSections_OrdersGroupsAndHidesEmptyOnes()
    {
        var later = TestTime.Task("更晚", dueDate: Today.AddDays(7), sortOrder: 5);
        var thisWeek = TestTime.Task("本周", dueDate: Today.AddDays(2), sortOrder: 10);
        var tomorrow = TestTime.Task("明天", dueDate: Today.AddDays(1), sortOrder: 15);
        var today = TestTime.Task("今天", dueDate: Today, sortOrder: 20);
        var overdue = TestTime.Task("逾期", dueDate: Today.AddDays(-1), sortOrder: 30);
        var unscheduled = TestTime.Task("未排期", sortOrder: 40);
        var starred = TestTime.Task("重点", starred: true, sortOrder: 50);
        var completed = TestTime.Task("已完成", completed: true, completedAt: Now);

        var sections = TaskRules.BuildOpenSections(new[] { later, thisWeek, tomorrow, unscheduled, today, starred, overdue, completed }, null, SortMode.Smart, Now);

        Assert.Equal(new[]
        {
            TaskGroup.Overdue, TaskGroup.Today, TaskGroup.Starred, TaskGroup.Unscheduled,
            TaskGroup.Tomorrow, TaskGroup.ThisWeek, TaskGroup.Later,
        }, sections.Select(s => s.Group));
        Assert.Equal(new[] { "逾期", "今天", "重点", "未排期", "明天", "本周", "更晚" }, sections.Select(s => s.Title));
        Assert.All(sections, section => Assert.NotEmpty(section.Tasks));
        Assert.DoesNotContain(completed, sections.SelectMany(s => s.Tasks));
    }

    [Fact]
    public void BuildOpenSections_AppliesProjectFilter()
    {
        var a1 = TestTime.Task("A1", projectId: "a", dueDate: Today);
        var a2 = TestTime.Task("A2", projectId: "a", starred: true);
        var b1 = TestTime.Task("B1", projectId: "b", dueDate: Today);

        var forA = TaskRules.BuildOpenSections(new[] { a1, a2, b1 }, "a", SortMode.Smart, Now);
        var forB = TaskRules.BuildOpenSections(new[] { a1, a2, b1 }, "b", SortMode.Smart, Now);

        Assert.Equal(2, forA.Sum(s => s.Tasks.Count));
        Assert.DoesNotContain(forA.SelectMany(s => s.Tasks), t => t.Id == b1.Id);
        Assert.Single(forB.SelectMany(s => s.Tasks));
        Assert.Equal(b1.Id, forB.Single().Tasks.Single().Id);
    }

    [Fact]
    public void SmartSort_UsesPriorityThenDueThenManualOrder()
    {
        var p2Early = TestTime.Task("P2 11:00", Priority.P2, Today, new TimeOnly(11, 0), sortOrder: 1);
        var p0Late = TestTime.Task("P0 14:00", Priority.P0, Today, new TimeOnly(14, 0), sortOrder: 2);
        var p1NoTime = TestTime.Task("P1 全天", Priority.P1, Today, sortOrder: 3);
        var p0Early = TestTime.Task("P0 12:00", Priority.P0, Today, new TimeOnly(12, 0), sortOrder: 4);
        var none = TestTime.Task("无优先级", Priority.None, Today, new TimeOnly(10, 30), sortOrder: 0);

        var sections = TaskRules.BuildOpenSections(new[] { p2Early, p0Late, p1NoTime, p0Early, none }, null, SortMode.Smart, Now);
        var titles = sections.Single(s => s.Group == TaskGroup.Today).Tasks.Select(t => t.Title).ToArray();

        // Date-only tasks sort at the end of the day, so P1 whole-day comes after the timed P0 items.
        Assert.Equal(new[] { "P0 12:00", "P0 14:00", "P1 全天", "P2 11:00", "无优先级" }, titles);
    }

    [Fact]
    public void SmartSort_OverdueUsesDueMomentAsTieBreaker()
    {
        var p1Old = TestTime.Task("P1 前天", Priority.P1, Today.AddDays(-2));
        var p1Recent = TestTime.Task("P1 昨天", Priority.P1, Today.AddDays(-1));
        var p0YesterdayLate = TestTime.Task("P0 昨天 18:00", Priority.P0, Today.AddDays(-1), new TimeOnly(18, 0));
        var p0YesterdayMorning = TestTime.Task("P0 昨天 08:00", Priority.P0, Today.AddDays(-1), new TimeOnly(8, 0));

        var sections = TaskRules.BuildOpenSections(new[] { p1Old, p1Recent, p0YesterdayLate, p0YesterdayMorning }, null, SortMode.Smart, Now);
        var titles = sections.Single(s => s.Group == TaskGroup.Overdue).Tasks.Select(t => t.Title).ToArray();

        Assert.Equal(new[] { "P0 昨天 08:00", "P0 昨天 18:00", "P1 前天", "P1 昨天" }, titles);
    }

    [Fact]
    public void ManualSort_UsesSortOrderAndRenumberFreezesSmartOrder()
    {
        var a = TestTime.Task("P2 A", Priority.P2, Today, sortOrder: 30);
        var b = TestTime.Task("P0 B", Priority.P0, Today, sortOrder: 10);
        var c = TestTime.Task("P1 C", Priority.P1, Today, sortOrder: 20);
        var tasks = new[] { a, b, c };

        var manualBefore = TaskRules.BuildOpenSections(tasks, null, SortMode.Manual, Now).Single().Tasks.Select(t => t.Title).ToArray();
        Assert.Equal(new[] { "P0 B", "P1 C", "P2 A" }, manualBefore);

        TaskRules.RenumberManual(tasks, Now);
        var manualAfter = TaskRules.BuildOpenSections(tasks, null, SortMode.Manual, Now).Single().Tasks.Select(t => t.Title).ToArray();
        var smart = TaskRules.BuildOpenSections(tasks, null, SortMode.Smart, Now).Single().Tasks.Select(t => t.Title).ToArray();
        Assert.Equal(smart, manualAfter);
        Assert.True(b.SortOrder < c.SortOrder && c.SortOrder < a.SortOrder);
    }

    [Fact]
    public void RenumberManual_OrdersByGroupBeforePriority()
    {
        var todayP0 = TestTime.Task("今天 P0", Priority.P0, Today, sortOrder: 1);
        var overdueP3 = TestTime.Task("逾期 P3", Priority.P3, Today.AddDays(-1), sortOrder: 2);
        var upcomingP0 = TestTime.Task("之后 P0", Priority.P0, Today.AddDays(2), sortOrder: 3);
        var tasks = new[] { todayP0, upcomingP0, overdueP3 };

        TaskRules.RenumberManual(tasks, Now);

        Assert.True(overdueP3.SortOrder < todayP0.SortOrder);
        Assert.True(todayP0.SortOrder < upcomingP0.SortOrder);
    }

    [Fact]
    public void MoveWithinGroup_ReordersTasksAndRejectsCrossGroupMoves()
    {
        var t1 = TestTime.Task("一", dueDate: Today, sortOrder: 10);
        var t2 = TestTime.Task("二", dueDate: Today, sortOrder: 20);
        var t3 = TestTime.Task("三", dueDate: Today, sortOrder: 30);
        var other = TestTime.Task("逾期", dueDate: Today.AddDays(-1), sortOrder: 40);
        var tasks = new[] { t1, t2, t3, other };

        Assert.True(TaskRules.MoveWithinGroup(tasks, t1.Id, t3.Id, insertAfter: true, Now));
        var order = TaskRules.BuildOpenSections(tasks, null, SortMode.Manual, Now)
            .Single(s => s.Group == TaskGroup.Today).Tasks.Select(t => t.Title).ToArray();
        Assert.Equal(new[] { "二", "三", "一" }, order);

        Assert.False(TaskRules.MoveWithinGroup(tasks, t1.Id, other.Id, insertAfter: true, Now));
        Assert.False(TaskRules.MoveWithinGroup(tasks, t1.Id, t1.Id, insertAfter: false, Now));
        // Rejected moves must not disturb the successful order; group order stays 逾期 before 今天.
        Assert.True(other.SortOrder < t2.SortOrder && t2.SortOrder < t3.SortOrder && t3.SortOrder < t1.SortOrder);
    }

    [Fact]
    public void MoveWithinGroup_InsertsBeforeTarget()
    {
        var t1 = TestTime.Task("一", dueDate: Today, sortOrder: 10);
        var t2 = TestTime.Task("二", dueDate: Today, sortOrder: 20);
        var t3 = TestTime.Task("三", dueDate: Today, sortOrder: 30);

        Assert.True(TaskRules.MoveWithinGroup(new[] { t1, t2, t3 }, t3.Id, t1.Id, insertAfter: false, Now));
        var order = TaskRules.BuildOpenSections(new[] { t1, t2, t3 }, null, SortMode.Manual, Now).Single().Tasks.Select(t => t.Title).ToArray();
        Assert.Equal(new[] { "三", "一", "二" }, order);
    }

    [Fact]
    public void GetCompleted_SortsByCompletedAtDescendingAndAppliesProjectFilter()
    {
        var old = TestTime.Task("旧", completed: true, projectId: "a", completedAt: Now.AddDays(-2));
        var recent = TestTime.Task("新", completed: true, projectId: "a", completedAt: Now.AddMinutes(-5));
        var otherProject = TestTime.Task("别的项目", completed: true, projectId: "b", completedAt: Now);

        var completed = TaskRules.GetCompleted(new[] { old, recent, otherProject }, "a");
        Assert.Equal(new[] { "新", "旧" }, completed.Select(t => t.Title));
        Assert.Equal(3, TaskRules.GetCompleted(new[] { old, recent, otherProject }, null).Count);
    }

    [Fact]
    public void CountActive_CountsOnlyOverdueAndToday()
    {
        var tasks = new[]
        {
            TestTime.Task("逾期", dueDate: Today.AddDays(-1)),
            TestTime.Task("今天过期", dueDate: Today, dueTime: new TimeOnly(9, 0)),
            TestTime.Task("今天晚些", dueDate: Today, dueTime: new TimeOnly(14, 0)),
            TestTime.Task("今天只有日期", dueDate: Today),
            TestTime.Task("之后", dueDate: Today.AddDays(1)),
            TestTime.Task("已完成今天", dueDate: Today, completed: true, completedAt: Now),
            TestTime.Task("项目B", dueDate: Today, projectId: "b"),
        };

        var all = TaskRules.CountActive(tasks, null, Now);
        Assert.Equal(2, all.Overdue);
        Assert.Equal(3, all.Today);
        Assert.Equal(5, all.Total);

        var projectA = TaskRules.CountActive(tasks.Where(t => t.ProjectId is null), null, Now);
        Assert.Equal(4, projectA.Total);
        var projectB = TaskRules.CountActive(tasks, "b", Now);
        Assert.Equal(1, projectB.Total);
        Assert.Equal(1, projectB.Today);
    }

    [Theory]
    [InlineData(0, 14, 30, "今天 14:30")]
    [InlineData(1, null, null, "明天")]
    [InlineData(2, 9, 5, "周三 09:05")]
    [InlineData(6, null, null, "周日")]
    [InlineData(7, null, null, "12月28日")]
    [InlineData(-1, null, null, "昨天")]
    [InlineData(-1, 8, 0, "昨天 08:00")]
    public void FormatDue_ProducesReadableLabels(int dayOffset, int? hour, int? minute, string expected)
    {
        var date = Today.AddDays(dayOffset);
        var task = TestTime.Task("t", dueDate: date, dueTime: hour is null ? null : new TimeOnly(hour.Value, minute ?? 0));
        Assert.Equal(expected, TaskRules.FormatDue(task, Now));
    }

    [Fact]
    public void FormatDue_IncludesYearWhenDifferent()
    {
        var task = TestTime.Task("t", dueDate: new DateOnly(2027, 1, 5), dueTime: new TimeOnly(8, 0));
        Assert.Equal("2027年1月5日 08:00", TaskRules.FormatDue(task, Now));
        Assert.Equal("2027年1月5日 周二 08:00", TaskRules.FormatFullDate(task));
    }

    [Fact]
    public void ReminderMoment_UsesDueTimeOrNineAmAndOffset()
    {
        var dateOnly = TestTime.Task("只有日期", dueDate: Today, dueTime: null);
        dateOnly.ReminderMinutesBefore = 0;
        var withTime = TestTime.Task("有日期时间", dueDate: Today, dueTime: new TimeOnly(14, 0));
        withTime.ReminderMinutesBefore = 30;
        var noReminder = TestTime.Task("不提醒", dueDate: Today);
        noReminder.ReminderMinutesBefore = null;

        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 0, 0, Now.Offset), TaskRules.ComputeReminderMoment(dateOnly, Now));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 13, 30, 0, Now.Offset), TaskRules.ComputeReminderMoment(withTime, Now));
        Assert.Null(TaskRules.ComputeReminderMoment(noReminder, Now));
    }

    [Fact]
    public void ScheduleNewReminder_DoesNotFireImmediatelyForPastMoments()
    {
        var future = TestTime.Task("未来", dueDate: Today, dueTime: new TimeOnly(14, 0));
        future.ReminderMinutesBefore = 0;
        var past = TestTime.Task("过去", dueDate: Today, dueTime: new TimeOnly(9, 0));
        past.ReminderMinutesBefore = 0;
        var pastDateOnly = TestTime.Task("过去日期", dueDate: Today);
        pastDateOnly.ReminderMinutesBefore = 0;

        Assert.Equal(new DateTimeOffset(2026, 12, 21, 14, 0, 0, Now.Offset), TaskRules.ScheduleNewReminder(future, Now));
        Assert.Null(TaskRules.ScheduleNewReminder(past, Now));
        Assert.Null(TaskRules.ScheduleNewReminder(pastDateOnly, Now));
    }

    [Fact]
    public void PriorityLabel_And_ReminderLabel()
    {
        Assert.Equal("P0", TaskRules.PriorityLabel(Priority.P0));
        Assert.Equal("P3", TaskRules.PriorityLabel(Priority.P3));
        Assert.Equal("", TaskRules.PriorityLabel(Priority.None));
        Assert.Equal("不提醒", TaskRules.FormatReminder(null));
        Assert.Equal("到期时", TaskRules.FormatReminder(0));
        Assert.Equal("提前 10 分钟", TaskRules.FormatReminder(10));
        Assert.Equal("提前 1 小时", TaskRules.FormatReminder(60));
        Assert.Equal("提前 1 天", TaskRules.FormatReminder(1440));
    }
}
