using System.Globalization;

namespace PaperEdge.Core;

public sealed record TaskSection(TaskGroup Group, string Title, IReadOnlyList<TodoItem> Tasks);

public sealed record OpenCounts(int Overdue, int Today)
{
    public int Total => Overdue + Today;
}

public sealed record ReminderPreset(int? MinutesBefore, string Label);

/// <summary>
/// Pure task rules: classification, sorting, due labels and reminder moments.
/// All date arithmetic uses the wall-clock offset carried by <c>now</c>, so tests are
/// deterministic regardless of the machine time zone.
/// </summary>
public static class TaskRules
{
    public static readonly TimeOnly DefaultReminderTime = new(9, 0);
    private static readonly TaskGroup[] GroupOrder =
    {
        TaskGroup.Overdue, TaskGroup.Today, TaskGroup.Starred, TaskGroup.Unscheduled,
        TaskGroup.Tomorrow, TaskGroup.ThisWeek, TaskGroup.Later,
    };

    public static readonly IReadOnlyList<ReminderPreset> ReminderPresets = new[]
    {
        new ReminderPreset(null, "不提醒"),
        new ReminderPreset(0, "到期时"),
        new ReminderPreset(10, "提前 10 分钟"),
        new ReminderPreset(30, "提前 30 分钟"),
        new ReminderPreset(60, "提前 1 小时"),
        new ReminderPreset(1440, "提前 1 天"),
    };

    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.DateTime);

    public static string GroupTitle(TaskGroup group) => group switch
    {
        TaskGroup.Overdue => "逾期",
        TaskGroup.Today => "今天",
        TaskGroup.Starred => "重点",
        TaskGroup.Unscheduled => "未排期",
        TaskGroup.Tomorrow => "明天",
        TaskGroup.ThisWeek => "本周",
        TaskGroup.Later => "更晚",
        _ => group.ToString(),
    };

    public static int PriorityRank(Priority priority) => (int)priority;

    public static string PriorityLabel(Priority priority) => priority switch
    {
        Priority.P0 => "P0",
        Priority.P1 => "P1",
        Priority.P2 => "P2",
        Priority.P3 => "P3",
        _ => "",
    };

    public static bool IsOverdue(TodoItem task, DateTimeOffset now)
    {
        if (task.DueDate is not { } dueDate) return false;
        var today = Today(now);
        if (dueDate < today) return true;
        if (dueDate > today) return false;
        if (task.DueTime is not { } dueTime) return false;
        var dueMoment = new DateTimeOffset(dueDate.ToDateTime(dueTime), now.Offset);
        return now > dueMoment;
    }

    /// <summary>Classifies an open task into exactly one visible group.</summary>
    public static TaskGroup Classify(TodoItem task, DateTimeOffset now)
    {
        if (IsOverdue(task, now)) return TaskGroup.Overdue;
        var today = Today(now);
        if (task.DueDate == today) return TaskGroup.Today;
        if (task.IsStarred) return TaskGroup.Starred;
        if (task.DueDate is null) return TaskGroup.Unscheduled;

        var dueDate = task.DueDate.Value;
        if (dueDate == today.AddDays(1)) return TaskGroup.Tomorrow;

        // "This week" covers the days after tomorrow through Sunday (Monday-first week).
        var endOfWeek = today.AddDays(((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7);
        if (dueDate <= endOfWeek) return TaskGroup.ThisWeek;

        return TaskGroup.Later;
    }

    /// <summary>Used only for sorting inside a group. Date-only tasks sort at the end of their day.</summary>
    public static DateTimeOffset DueSortValue(TodoItem task, DateTimeOffset now)
    {
        if (task.DueDate is not { } dueDate) return DateTimeOffset.MaxValue;
        var time = task.DueTime ?? new TimeOnly(23, 59, 59);
        return new DateTimeOffset(dueDate.ToDateTime(time), now.Offset);
    }

    public static int CompareSmart(TodoItem a, TodoItem b, DateTimeOffset now)
    {
        var compare = PriorityRank(a.Priority).CompareTo(PriorityRank(b.Priority));
        if (compare != 0) return compare;

        compare = DueSortValue(a, now).UtcDateTime.CompareTo(DueSortValue(b, now).UtcDateTime);
        if (compare != 0) return compare;

        compare = a.SortOrder.CompareTo(b.SortOrder);
        if (compare != 0) return compare;

        compare = a.CreatedAt.CompareTo(b.CreatedAt);
        if (compare != 0) return compare;

        return string.CompareOrdinal(a.Id, b.Id);
    }

    public static int CompareManual(TodoItem a, TodoItem b)
    {
        var compare = a.SortOrder.CompareTo(b.SortOrder);
        if (compare != 0) return compare;
        compare = a.CreatedAt.CompareTo(b.CreatedAt);
        if (compare != 0) return compare;
        return string.CompareOrdinal(a.Id, b.Id);
    }

    public static IReadOnlyList<TaskSection> BuildOpenSections(
        IEnumerable<TodoItem> allTasks,
        string? projectId,
        SortMode sortMode,
        DateTimeOffset now)
    {
        var open = allTasks
            .Where(t => !t.IsCompleted && (projectId is null || t.ProjectId == projectId))
            .ToList();

        var sections = new List<TaskSection>();
        foreach (var group in GroupOrder)
        {
            var items = open.Where(t => Classify(t, now) == group).ToList();
            if (items.Count == 0) continue;

            if (sortMode == SortMode.Manual)
            {
                items.Sort(CompareManual);
            }
            else
            {
                items.Sort((a, b) => CompareSmart(a, b, now));
            }

            sections.Add(new TaskSection(group, GroupTitle(group), items));
        }

        return sections;
    }

    public static IReadOnlyList<TodoItem> GetCompleted(IEnumerable<TodoItem> allTasks, string? projectId)
    {
        return allTasks
            .Where(t => t.IsCompleted && (projectId is null || t.ProjectId == projectId))
            .OrderByDescending(t => t.CompletedAt ?? DateTimeOffset.MinValue)
            .ThenBy(t => t, Comparer<TodoItem>.Create(CompareManual))
            .ToList();
    }

    public static OpenCounts CountActive(IEnumerable<TodoItem> allTasks, string? projectId, DateTimeOffset now)
    {
        var overdue = 0;
        var today = 0;
        var day = Today(now);
        foreach (var task in allTasks)
        {
            if (task.IsCompleted) continue;
            if (projectId is not null && task.ProjectId != projectId) continue;
            if (IsOverdue(task, now)) overdue++;
            else if (task.DueDate == day) today++;
        }
        return new OpenCounts(overdue, today);
    }

    public static OpenCounts CountCapsule(IEnumerable<TodoItem> allTasks, DateTimeOffset now)
        => CountActive(allTasks, projectId: null, now);

    /// <summary>
    /// Freezes the current smart order into SortOrder values, so switching to manual sorting
    /// does not visibly shuffle the list. Completed tasks are left untouched.
    /// </summary>
    public static void RenumberManual(IEnumerable<TodoItem> allTasks, DateTimeOffset now)
    {
        var open = allTasks.Where(t => !t.IsCompleted).ToList();
        var ordered = new List<TodoItem>(open.Count);
        foreach (var group in GroupOrder)
        {
            var items = open.Where(t => Classify(t, now) == group).ToList();
            items.Sort((a, b) => CompareSmart(a, b, now));
            ordered.AddRange(items);
        }

        // Any task not seen (should not happen) still gets a deterministic order.
        foreach (var rest in open.Where(t => !ordered.Contains(t)).OrderBy(t => t.CreatedAt).ThenBy(t => t.Id))
        {
            ordered.Add(rest);
        }

        var order = 10.0;
        foreach (var task in ordered)
        {
            task.SortOrder = order;
            order += 10.0;
        }
    }

    public static double NextSortOrder(IEnumerable<TodoItem> allTasks)
    {
        var max = 0.0;
        foreach (var task in allTasks)
        {
            if (double.IsFinite(task.SortOrder) && task.SortOrder > max) max = task.SortOrder;
        }
        return max + 10.0;
    }

    /// <summary>
    /// Reorders a task inside its group in manual mode. All open tasks are renumbered so
    /// the manual order stays consistent across project filters.
    /// </summary>
    public static bool MoveWithinGroup(
        IList<TodoItem> allTasks,
        string movedId,
        string targetId,
        bool insertAfter,
        DateTimeOffset now)
    {
        if (string.Equals(movedId, targetId, StringComparison.Ordinal)) return false;

        var moved = allTasks.FirstOrDefault(t => t.Id == movedId);
        var target = allTasks.FirstOrDefault(t => t.Id == targetId);
        if (moved is null || target is null || moved.IsCompleted || target.IsCompleted) return false;

        var group = Classify(moved, now);
        if (group != Classify(target, now)) return false;

        var open = allTasks.Where(t => !t.IsCompleted).ToList();
        var groupList = open
            .Where(t => Classify(t, now) == group)
            .OrderBy(t => t, Comparer<TodoItem>.Create(CompareManual))
            .ToList();

        groupList.Remove(moved);
        var targetIndex = groupList.FindIndex(t => t.Id == targetId);
        if (targetIndex < 0) return false;
        groupList.Insert(insertAfter ? targetIndex + 1 : targetIndex, moved);

        var order = 10.0;
        foreach (var currentGroup in GroupOrder)
        {
            var list = currentGroup == group
                ? groupList
                : open.Where(t => Classify(t, now) == currentGroup)
                    .OrderBy(t => t, Comparer<TodoItem>.Create(CompareManual))
                    .ToList();

            foreach (var task in list)
            {
                task.SortOrder = order;
                order += 10.0;
            }
        }

        return true;
    }

    /// <summary>The due moment used for reminders. Date-only tasks use 09:00 local wall-clock.</summary>
    public static DateTimeOffset? ComputeReminderMoment(TodoItem task, DateTimeOffset now)
    {
        if (task.DueDate is not { } dueDate || task.ReminderMinutesBefore is not { } minutesBefore) return null;
        var time = task.DueTime ?? DefaultReminderTime;
        var dueMoment = new DateTimeOffset(dueDate.ToDateTime(time), now.Offset);
        return dueMoment.AddMinutes(-minutesBefore);
    }

    /// <summary>
    /// Schedules a newly created or edited task. A reminder moment that is already in the past
    /// is not fired immediately (only persisted reminders participate in catch-up).
    /// </summary>
    public static DateTimeOffset? ScheduleNewReminder(TodoItem task, DateTimeOffset now)
    {
        var at = ComputeReminderMoment(task, now);
        return at is { } moment && moment > now ? moment : null;
    }

    public static string FormatReminder(int? minutesBefore) => minutesBefore switch
    {
        null => "不提醒",
        0 => "到期时",
        10 => "提前 10 分钟",
        30 => "提前 30 分钟",
        60 => "提前 1 小时",
        1440 => "提前 1 天",
        < 60 => $"提前 {minutesBefore} 分钟",
        < 1440 => $"提前 {minutesBefore / 60.0:0.#} 小时",
        _ => $"提前 {minutesBefore / 1440.0:0.#} 天",
    };

    public static string FormatDue(TodoItem task, DateTimeOffset now)
    {
        if (task.DueDate is not { } dueDate) return "";
        var today = Today(now);
        string day;
        if (dueDate == today) day = "今天";
        else if (dueDate == today.AddDays(1)) day = "明天";
        else if (dueDate == today.AddDays(-1)) day = "昨天";
        else if (dueDate > today && dueDate <= today.AddDays(6)) day = WeekdayName(dueDate.DayOfWeek);
        else if (dueDate.Year == today.Year) day = $"{dueDate.Month}月{dueDate.Day}日";
        else day = $"{dueDate.Year}年{dueDate.Month}月{dueDate.Day}日";

        return task.DueTime is { } time
            ? $"{day} {time.ToString("HH\\:mm", CultureInfo.InvariantCulture)}"
            : day;
    }

    public static string WeekdayName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日",
    };

    public static string FormatFullDate(TodoItem task)
    {
        if (task.DueDate is not { } date) return "";
        var text = $"{date.Year}年{date.Month}月{date.Day}日 {WeekdayName(date.DayOfWeek)}";
        if (task.DueTime is { } time) text += " " + time.ToString("HH\\:mm", CultureInfo.InvariantCulture);
        return text;
    }
}
