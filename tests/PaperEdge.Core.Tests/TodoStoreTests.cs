using PaperEdge.Core;
using Xunit;

namespace PaperEdge.Core.Tests;

public class TodoStoreTests
{
    private static readonly DateTimeOffset Now = TestTime.Now; // 2026-12-21 10:00 +08:00
    private static readonly DateOnly Today = new(2026, 12, 21);

    private static (TodoStore Store, FakeClock Clock) NewStore(Func<DateTimeOffset>? clock = null)
    {
        var fakeClock = new FakeClock(Now);
        var store = new TodoStore(new AppData(), clock ?? fakeClock.Get);
        return (store, fakeClock);
    }

    private static TaskDraft DraftFrom(TodoItem task)
    {
        return new TaskDraft
        {
            Title = task.Title,
            Notes = task.Notes,
            Priority = task.Priority,
            DueDate = task.DueDate,
            DueTime = task.DueTime,
            ReminderMinutesBefore = task.ReminderMinutesBefore,
            ProjectId = task.ProjectId,
            IsStarred = task.IsStarred,
            Subtasks = task.Subtasks.Select(s => s.Clone()).ToList(),
        };
    }

    private static TaskDraft QuickDraft(string title, Priority priority = Priority.None, DateOnly? due = null, TimeOnly? time = null, int? reminder = null, string? project = null)
    {
        return new TaskDraft { Title = title, Priority = priority, DueDate = due, DueTime = time, ReminderMinutesBefore = reminder, ProjectName = project };
    }

    [Fact]
    public void AddTask_NormalizesFields_CreatesProjectAndSchedulesReminder()
    {
        var (store, _) = NewStore();

        var task = store.AddTask(new TaskDraft
        {
            Title = "  写周报  ",
            Notes = "  本周进展  ",
            Priority = Priority.P1,
            DueDate = Today,
            DueTime = new TimeOnly(14, 0),
            ReminderMinutesBefore = 0,
            ProjectName = "项目A",
            Subtasks =
            {
                new Subtask { Title = "  拉取数据  " },
                new Subtask { Title = "   " },
            },
        });

        Assert.Equal("写周报", task.Title);
        Assert.Equal("本周进展", task.Notes);
        var project = Assert.Single(store.Projects);
        Assert.Equal("项目A", project.Name);
        Assert.Equal(TodoStore.ProjectPalette[0], project.Color);
        Assert.Equal(project.Id, task.ProjectId);
        var subtask = Assert.Single(task.Subtasks);
        Assert.Equal("拉取数据", subtask.Title);
        Assert.False(string.IsNullOrWhiteSpace(subtask.Id));
        Assert.Equal(0, task.ReminderMinutesBefore);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 14, 0, 0, Now.Offset), task.NextReminderAt);
        Assert.Equal(10, task.SortOrder);
        Assert.Equal(Now, task.CreatedAt);
        Assert.Equal(Now, task.UpdatedAt);
        Assert.False(task.IsCompleted);
        Assert.True(store.CanUndo);
        Assert.Equal(1, store.UndoCount);
    }

    [Fact]
    public void AddTask_EmptyTitle_ThrowsWithoutChangingStore()
    {
        var (store, _) = NewStore();

        Assert.Throws<ArgumentException>(() => store.AddTask(new TaskDraft { Title = "   " }));
        Assert.Empty(store.Tasks);
        Assert.Empty(store.Projects);
        Assert.False(store.CanUndo);
    }

    [Fact]
    public void AddTask_TruncatesLongFields_AndDropsInvalidValues()
    {
        var (store, _) = NewStore();
        var draft = new TaskDraft
        {
            Title = new string('标', 350),
            Notes = new string('注', 6000),
            ReminderMinutesBefore = 10,
            DueDate = null,
            DueTime = new TimeOnly(9, 0),
            Subtasks =
            {
                new Subtask { Title = new string('子', 250) },
                new Subtask { Title = "   " },
            },
        };

        var task = store.AddTask(draft);

        Assert.Equal(TodoStore.MaxTitleLength, task.Title.Length);
        Assert.Equal(TodoStore.MaxNotesLength, task.Notes.Length);
        var subtask = Assert.Single(task.Subtasks);
        Assert.Equal(TodoStore.MaxSubtaskLength, subtask.Title.Length);
        Assert.Null(task.DueTime);
        Assert.Null(task.ReminderMinutesBefore);
        Assert.Null(task.NextReminderAt);
    }

    [Fact]
    public void AddQuickTask_CreatesAndReusesProject_CaseInsensitively()
    {
        var (store, _) = NewStore();

        var first = store.AddQuickTask(QuickAddParser.Parse("写周报 #项目A !p1 @明天18:00", Now));
        var project = Assert.Single(store.Projects);
        Assert.Equal("项目A", project.Name);
        Assert.Equal(TodoStore.ProjectPalette[0], project.Color);
        Assert.Equal(project.Id, first.ProjectId);
        Assert.Equal(Priority.P1, first.Priority);
        Assert.Equal(Today.AddDays(1), first.DueDate);
        Assert.Equal(new TimeOnly(18, 0), first.DueTime);
        Assert.Equal(0, first.ReminderMinutesBefore);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 18, 0, 0, Now.Offset), first.NextReminderAt);

        var second = store.AddQuickTask(QuickAddParser.Parse("同步进度 #项目a @今天14:00", Now));
        Assert.Single(store.Projects);
        Assert.Equal(project.Id, second.ProjectId);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 14, 0, 0, Now.Offset), second.NextReminderAt);

        var third = store.AddQuickTask(QuickAddParser.Parse("无日期 #项目B", Now));
        Assert.Equal(2, store.Projects.Count);
        var projectB = store.Projects.Single(p => p.Name == "项目B");
        Assert.Equal(TodoStore.ProjectPalette[1], projectB.Color);
        Assert.Null(third.ReminderMinutesBefore);
        Assert.Null(third.NextReminderAt);
        Assert.Equal(projectB.Id, third.ProjectId);
    }

    [Fact]
    public void AddQuickTask_PastDueTime_DoesNotScheduleImmediateReminder()
    {
        var (store, _) = NewStore();
        var task = store.AddQuickTask(QuickAddParser.Parse("站会 @今天09:00", Now));

        Assert.Equal(0, task.ReminderMinutesBefore);
        Assert.Null(task.NextReminderAt);
        Assert.True(TaskRules.IsOverdue(task, Now));
    }

    [Fact]
    public void UpdateTask_WithNoChanges_ReturnsFalseAndDoesNotGrowUndoStack()
    {
        var (store, clock) = NewStore();
        var task = store.AddTask(QuickDraft("原任务", Priority.P1, Today, new TimeOnly(14, 0), 0));
        clock.Now = Now.AddMinutes(5);

        var changed = store.UpdateTask(task.Id, DraftFrom(task));

        Assert.False(changed);
        Assert.Equal(1, store.UndoCount);
        Assert.Equal(Now, task.UpdatedAt);
    }

    [Fact]
    public void UpdateTask_TitleOnly_PreservesSnoozedReminder()
    {
        var (store, clock) = NewStore();
        var task = store.AddTask(QuickDraft("原任务", due: Today, time: new TimeOnly(14, 0), reminder: 0));
        store.SetNextReminder(task.Id, new DateTimeOffset(2026, 12, 21, 11, 0, 0, Now.Offset));
        Assert.Equal(1, store.UndoCount); // snooze is not undoable

        clock.Now = Now.AddMinutes(3);
        var draft = DraftFrom(task);
        draft.Title = "改名后的任务";
        draft.Notes = "补充备注";
        Assert.True(store.UpdateTask(task.Id, draft));

        Assert.Equal("改名后的任务", task.Title);
        Assert.Equal("补充备注", task.Notes);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 11, 0, 0, Now.Offset), task.NextReminderAt);
        Assert.Equal(clock.Now, task.UpdatedAt);
        Assert.Equal(2, store.UndoCount);
    }

    [Fact]
    public void UpdateTask_ChangingDueOrReminder_RecomputesSchedule()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("任务", due: Today, time: new TimeOnly(14, 0), reminder: 0));

        var draft = DraftFrom(task);
        draft.DueTime = new TimeOnly(15, 0);
        Assert.True(store.UpdateTask(task.Id, draft));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 15, 0, 0, Now.Offset), task.NextReminderAt);

        draft = DraftFrom(task);
        draft.ReminderMinutesBefore = 30;
        Assert.True(store.UpdateTask(task.Id, draft));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 14, 30, 0, Now.Offset), task.NextReminderAt);

        draft = DraftFrom(task);
        draft.DueDate = null;
        draft.DueTime = new TimeOnly(16, 0);
        draft.ReminderMinutesBefore = 10;
        Assert.True(store.UpdateTask(task.Id, draft));
        Assert.Null(task.DueDate);
        Assert.Null(task.DueTime);
        Assert.Null(task.ReminderMinutesBefore);
        Assert.Null(task.NextReminderAt);
    }

    [Fact]
    public void UpdateTask_ChangingDueIntoPast_ClearsSchedule()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("任务", due: Today, time: new TimeOnly(14, 0), reminder: 0));

        var draft = DraftFrom(task);
        draft.DueTime = new TimeOnly(9, 0);
        Assert.True(store.UpdateTask(task.Id, draft));

        Assert.Null(task.NextReminderAt);
        Assert.True(TaskRules.IsOverdue(task, Now));
    }

    [Fact]
    public void SetCompleted_ParentBlockedUntilSubtasksDone_ThenUncheckResetsChildren()
    {
        var (store, clock) = NewStore();
        var task = store.AddTask(new TaskDraft
        {
            Title = "发布",
            DueDate = Today,
            DueTime = new TimeOnly(14, 0),
            ReminderMinutesBefore = 0,
            Subtasks = { new Subtask { Title = "A" }, new Subtask { Title = "B" } },
        });

        // Open subtasks block direct completion, without mutating tasks or adding an undo step.
        clock.Now = Now.AddMinutes(10);
        var undoCount = store.UndoCount;
        Assert.False(store.SetCompleted(task.Id, true));
        Assert.False(task.IsCompleted);
        Assert.Null(task.CompletedAt);
        Assert.All(task.Subtasks, s => Assert.False(s.IsDone));
        Assert.NotNull(task.NextReminderAt);
        Assert.Equal(undoCount, store.UndoCount);

        // Checking every subtask leaves the parent open (the UI asks the user first).
        Assert.True(store.SetSubtaskDone(task.Id, task.Subtasks[0].Id, true));
        Assert.True(store.SetSubtaskDone(task.Id, task.Subtasks[1].Id, true));
        Assert.False(task.IsCompleted);
        Assert.Null(task.CompletedAt);
        Assert.All(task.Subtasks, s => Assert.True(s.IsDone));
        Assert.NotNull(task.NextReminderAt);

        // Explicit confirmation completes the parent and clears its reminder.
        Assert.True(store.SetCompleted(task.Id, true));
        Assert.True(task.IsCompleted);
        Assert.Equal(clock.Now, task.CompletedAt);
        Assert.Null(task.NextReminderAt);

        // Unchecking the completed parent reopens it and clears its subtasks.
        clock.Now = Now.AddMinutes(20);
        Assert.True(store.SetCompleted(task.Id, false));
        Assert.False(task.IsCompleted);
        Assert.Null(task.CompletedAt);
        Assert.All(task.Subtasks, s => Assert.False(s.IsDone));
        Assert.Null(task.NextReminderAt);

        Assert.False(store.SetCompleted(task.Id, false));
    }

    [Fact]
    public void SetCompleted_TaskWithoutSubtasks_CanCompleteDirectly()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("独立任务"));

        Assert.True(store.SetCompleted(task.Id, true));
        Assert.True(task.IsCompleted);
    }

    [Fact]
    public void SetSubtaskDone_DoesNotAutoCompleteParent_ButReopensCompletedParent()
    {
        var (store, clock) = NewStore();
        var task = store.AddTask(new TaskDraft
        {
            Title = "发布",
            DueDate = Today,
            DueTime = new TimeOnly(14, 0),
            ReminderMinutesBefore = 0,
            Subtasks = { new Subtask { Title = "A" }, new Subtask { Title = "B" } },
        });
        var a = task.Subtasks[0];
        var b = task.Subtasks[1];

        Assert.True(store.SetSubtaskDone(task.Id, a.Id, true));
        Assert.False(task.IsCompleted);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 14, 0, 0, Now.Offset), task.NextReminderAt);

        clock.Now = Now.AddMinutes(5);
        Assert.True(store.SetSubtaskDone(task.Id, b.Id, true));
        Assert.False(task.IsCompleted); // checking the last subtask only asks the UI to confirm
        Assert.Null(task.CompletedAt);
        Assert.NotNull(task.NextReminderAt);
        Assert.All(task.Subtasks, s => Assert.True(s.IsDone));

        Assert.True(store.SetCompleted(task.Id, true));
        Assert.True(task.IsCompleted);
        Assert.Equal(clock.Now, task.CompletedAt);
        Assert.Null(task.NextReminderAt);

        clock.Now = Now.AddMinutes(10);
        Assert.True(store.SetSubtaskDone(task.Id, a.Id, false));
        Assert.False(task.IsCompleted);
        Assert.Null(task.CompletedAt);
        Assert.Null(task.NextReminderAt);
        Assert.True(b.IsDone);

        Assert.False(store.SetSubtaskDone(task.Id, a.Id, false));
    }

    [Fact]
    public void UpdateTask_AddingUncheckedSubtask_ReopensCompletedParent_AndAllDoneLeavesParentOpenUntilConfirmed()
    {
        var (store, clock) = NewStore();
        var task = store.AddTask(new TaskDraft
        {
            Title = "发布",
            DueDate = Today,
            DueTime = new TimeOnly(14, 0),
            ReminderMinutesBefore = 0,
            Subtasks = { new Subtask { Title = "A", IsDone = true }, new Subtask { Title = "B", IsDone = true } },
        });
        store.SetCompleted(task.Id, true);
        clock.Now = Now.AddMinutes(5);

        var draft = DraftFrom(task);
        draft.Subtasks.Add(new Subtask { Title = "C" });
        Assert.True(store.UpdateTask(task.Id, draft));
        Assert.False(task.IsCompleted);
        Assert.Null(task.CompletedAt);
        Assert.Null(task.NextReminderAt);
        Assert.Equal(3, task.Subtasks.Count);

        clock.Now = Now.AddMinutes(10);
        draft = DraftFrom(task);
        draft.Subtasks.Single(s => s.Title == "C").IsDone = true;
        Assert.True(store.UpdateTask(task.Id, draft));
        Assert.False(task.IsCompleted); // all done, but parent waits for explicit confirmation
        Assert.Null(task.CompletedAt);
        Assert.All(task.Subtasks, s => Assert.True(s.IsDone));

        Assert.True(store.SetCompleted(task.Id, true));
        Assert.True(task.IsCompleted);
        Assert.Equal(clock.Now, task.CompletedAt);
    }

    [Fact]
    public void UpdateTask_ChangingReminderOnCompletedTask_DoesNotSchedule()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("任务", due: Today, time: new TimeOnly(14, 0), reminder: 0));
        store.SetCompleted(task.Id, true);

        var draft = DraftFrom(task);
        draft.ReminderMinutesBefore = 10;
        Assert.True(store.UpdateTask(task.Id, draft));

        Assert.True(task.IsCompleted);
        Assert.Null(task.NextReminderAt);
    }

    [Fact]
    public void DeleteTask_AndUndo_RestoreTask()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("任务"));

        Assert.True(store.DeleteTask(task.Id));
        Assert.Empty(store.Tasks);
        Assert.True(store.CanUndo);

        Assert.True(store.Undo());
        var restored = Assert.Single(store.Tasks);
        Assert.Equal("任务", restored.Title);
        Assert.True(store.CanUndo); // the original "add" step is still undoable

        Assert.True(store.Undo());
        Assert.Empty(store.Tasks);
        Assert.False(store.CanUndo);
    }

    [Fact]
    public void ClearCompleted_RespectsProjectFilter_AndUndoRestores()
    {
        var (store, _) = NewStore();
        var a = store.AddTask(QuickDraft("A 完成", project: "项目A"));
        var b = store.AddTask(QuickDraft("B 完成", project: "项目B"));
        var c = store.AddTask(QuickDraft("A 未完成", project: "项目A"));
        store.SetCompleted(a.Id, true);
        store.SetCompleted(b.Id, true);

        Assert.Equal(1, store.ClearCompleted(a.ProjectId));
        Assert.DoesNotContain(store.Tasks, t => t.Id == a.Id);
        Assert.Contains(store.Tasks, t => t.Id == b.Id);
        Assert.Contains(store.Tasks, t => t.Id == c.Id);

        Assert.True(store.Undo());
        Assert.Contains(store.Tasks, t => t.Id == a.Id);

        Assert.Equal(2, store.ClearCompleted(null));
        Assert.Equal(new[] { c.Id }, store.Tasks.Select(t => t.Id));
        Assert.True(store.Undo());
        Assert.Equal(3, store.Tasks.Count);
    }

    [Fact]
    public void Undo_RestoresProjectDeletionAndAssignments()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("A", project: "项目A"));
        var project = Assert.Single(store.Projects);

        Assert.True(store.DeleteProject(project.Id));
        Assert.Empty(store.Projects);
        Assert.Null(task.ProjectId);

        Assert.True(store.Undo());
        Assert.Single(store.Projects);
        Assert.Equal(project.Id, store.Tasks.Single().ProjectId);
    }

    [Fact]
    public void ProjectOperations_RespectUniquenessAndCycleColors()
    {
        var (store, _) = NewStore();
        var a = store.GetOrCreateProject("项目A");
        Assert.Same(a, store.GetOrCreateProject("项目a"));

        var b = store.GetOrCreateProject("项目B");
        Assert.Equal(TodoStore.ProjectPalette[1], b.Color);
        Assert.Throws<InvalidOperationException>(() => store.RenameProject(b.Id, "项目A"));
        Assert.True(store.RenameProject(b.Id, "项目C"));
        Assert.Equal("项目C", b.Name);

        var before = b.Color;
        Assert.True(store.CycleProjectColor(b.Id));
        Assert.NotEqual(before, b.Color);
        Assert.Equal(TodoStore.ProjectPalette[2], b.Color);
    }

    [Fact]
    public void UpdateSettings_IsNotUndoable_AndDoesNotAffectTaskUndo()
    {
        var (store, _) = NewStore();
        store.AddTask(QuickDraft("任务"));
        Assert.True(store.UpdateSettings(s => s.Theme = AppTheme.Dark));
        Assert.Single(store.Tasks);

        Assert.True(store.Undo());
        Assert.Empty(store.Tasks);
        Assert.Equal(AppTheme.Dark, store.Settings.Theme);

        Assert.False(store.UpdateSettings(s => s.Theme = AppTheme.Dark));
    }

    [Fact]
    public void UndoDepth_IsLimitedTo25()
    {
        var (store, _) = NewStore();
        for (var i = 0; i < 30; i++) store.AddTask(QuickDraft($"任务 {i}"));

        Assert.Equal(TodoStore.MaxUndo, store.UndoCount);
        var undone = 0;
        while (store.Undo()) undone++;

        Assert.Equal(TodoStore.MaxUndo, undone);
        Assert.Equal(5, store.Tasks.Count);
    }

    [Fact]
    public void SetNextReminder_DoesNotCreateUndoEntry()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("任务", due: Today, time: new TimeOnly(14, 0), reminder: 0));
        var undoBefore = store.UndoCount;

        store.SetNextReminder(task.Id, Now.AddMinutes(15));

        Assert.Equal(undoBefore, store.UndoCount);
        Assert.Equal(Now.AddMinutes(15), task.NextReminderAt);
        store.SetNextReminder(task.Id, null);
        Assert.Null(task.NextReminderAt);
    }

    [Fact]
    public void ToggleStar_AndUndo()
    {
        var (store, _) = NewStore();
        var task = store.AddTask(QuickDraft("任务"));

        Assert.True(store.ToggleStar(task.Id));
        Assert.True(task.IsStarred);
        Assert.Equal(TaskGroup.Starred, TaskRules.Classify(task, Now));
        Assert.True(store.Undo());
        Assert.False(store.Tasks.Single().IsStarred);
    }

    [Fact]
    public void SetSortMode_Manual_FreezesSmartOrder_AndAllowsMoveWithinGroup()
    {
        var (store, _) = NewStore();
        var a = store.AddTask(QuickDraft("A P2", Priority.P2, Today));
        var b = store.AddTask(QuickDraft("B P0", Priority.P0, Today));
        var c = store.AddTask(QuickDraft("C 逾期", Priority.P3, Today.AddDays(-1)));
        var d = store.AddTask(QuickDraft("D 未排期"));
        var e = store.AddTask(QuickDraft("E P1", Priority.P1, Today));

        // Smart top-level order: C (overdue) | B, E, A (today) | D (unscheduled)
        store.SetSortMode(SortMode.Manual);
        Assert.Equal(SortMode.Manual, store.Settings.SortMode);
        var manual = TaskRules.BuildOpenSections(store.Tasks, null, SortMode.Manual, Now).SelectMany(s => s.Tasks).Select(t => t.Title).ToArray();
        Assert.Equal(new[] { "C 逾期", "B P0", "E P1", "A P2", "D 未排期" }, manual);

        Assert.True(store.MoveTask(a.Id, b.Id, insertAfter: false));
        manual = TaskRules.BuildOpenSections(store.Tasks, null, SortMode.Manual, Now).SelectMany(s => s.Tasks).Select(t => t.Title).ToArray();
        Assert.Equal(new[] { "C 逾期", "A P2", "B P0", "E P1", "D 未排期" }, manual);

        // Moving across groups is rejected.
        Assert.False(store.MoveTask(a.Id, c.Id, insertAfter: true));
        Assert.False(store.MoveTask(a.Id, d.Id, insertAfter: true));
    }

    [Fact]
    public void MoveTask_InSmartMode_IsIgnored()
    {
        var (store, _) = NewStore();
        var a = store.AddTask(QuickDraft("A P1", Priority.P1, Today));
        var b = store.AddTask(QuickDraft("B P2", Priority.P2, Today));

        Assert.False(store.MoveTask(a.Id, b.Id, insertAfter: true));
    }
}
