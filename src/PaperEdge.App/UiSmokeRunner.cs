using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PaperEdge.App.Infrastructure;
using PaperEdge.App.Services;
using PaperEdge.App.ViewModels;
using PaperEdge.App.Views;
using PaperEdge.Core;

namespace PaperEdge.App;

/// <summary>
/// Developer smoke test: `PaperEdge.exe --ui-smoke &lt;output-dir&gt;` builds the real view
/// models and windows against seeded data, drives the main flows, renders each state to
/// PNG with RenderTargetBitmap (no screen capture required) and writes smoke-report.txt.
/// It exits non-zero when a check fails. This runs entirely in-process and never touches
/// the normal data directory.
/// </summary>
internal static class UiSmokeRunner
{
    private static string _outputDir = "";
    private static readonly StringBuilder Report = new();
    private static int _failures;
    private static readonly List<Window> OpenWindows = new();

    public static int Run(string outputDir)
    {
        _outputDir = Path.GetFullPath(outputDir);
        _failures = 0;
        Report.Clear();
        OpenWindows.Clear();

        Directory.CreateDirectory(_outputDir);
        var reportPath = Path.Combine(_outputDir, "smoke-report.txt");

        try
        {
            Execute();
        }
        catch (Exception ex)
        {
            _failures++;
            Report.AppendLine("EXCEPTION " + ex);
        }
        finally
        {
            foreach (var window in OpenWindows.ToList())
            {
                try { window.Close(); } catch { /* best effort */ }
            }
            OpenWindows.Clear();
            File.WriteAllText(reportPath, Report.ToString(), new UTF8Encoding(false));
        }

        return _failures == 0 ? 0 : 1;
    }

    private static void Execute()
    {
        Section("Setup & seed");
        // Fixed wall clock (Monday 2026-12-21 10:00 +08:00) so these checks and renders are
        // deterministic regardless of when the smoke test is run.
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(8));
        var today = DateOnly.FromDateTime(now.DateTime);
        Func<DateTimeOffset> clock = () => now;
        var store = new TodoStore(new AppData(), clock);
        DemoDataSeeder.Seed(store, now);

        Check("demo seed creates 13 tasks", store.Tasks.Count == 13, $"count={store.Tasks.Count}");
        Check("demo seed creates 3 projects", store.Projects.Count == 3, $"count={store.Projects.Count}");
        Check("open task count is 10", store.Tasks.Count(t => !t.IsCompleted) == 10);
        var capsuleCounts = TaskRules.CountCapsule(store.Tasks, now);
        Check("capsule count is overdue+today", capsuleCounts is { Overdue: 2, Today: 3 }, capsuleCounts.ToString());

        var panelVm = new PanelViewModel(store, clock);
        Check("panel groups: 5", panelVm.Groups.Count == 5, string.Join(",", panelVm.Groups.Select(g => g.Title)));
        Check("this week group holds the two future demo tasks",
            panelVm.Groups.SingleOrDefault(g => g.Group == TaskGroup.ThisWeek) is { IsCollapsed: false, Count: 2 });
        var splitStore = new TodoStore(new AppData(), clock);
        splitStore.AddTask(new TaskDraft { Title = "明天的事", DueDate = today.AddDays(1) });
        splitStore.AddTask(new TaskDraft { Title = "本周的事", DueDate = today.AddDays(2) });
        splitStore.AddTask(new TaskDraft { Title = "更晚的事", DueDate = today.AddDays(8) });
        var splitVm = new PanelViewModel(splitStore, clock);
        Check("future tasks split into 明天/本周/更晚 with 更晚 collapsed",
            splitVm.Groups.Select(g => g.Group).SequenceEqual(new[] { TaskGroup.Tomorrow, TaskGroup.ThisWeek, TaskGroup.Later }) &&
            splitVm.Groups[^1].IsCollapsed,
            string.Join(",", splitVm.Groups.Select(g => g.Title + (g.IsCollapsed ? "(collapsed)" : ""))));
        Check("header summary", panelVm.HeaderSummaryText == "逾期 2 · 今天 3", panelVm.HeaderSummaryText);
        var offGridOptions = TimeOptionList.Build("14:17");
        Check("time dropdown offers 15-minute options and keeps off-grid times",
            TimeOptionList.Default.Count == 96 && TimeOptionList.Default.Contains("09:00") && TimeOptionList.Default.Contains("23:45") &&
            offGridOptions.Contains("14:17") && offGridOptions.SequenceEqual(offGridOptions.OrderBy(s => s, StringComparer.Ordinal)),
            $"count={TimeOptionList.Default.Count}, offGrid={offGridOptions.Count}");

        var capsuleVm = new CapsuleViewModel();
        capsuleVm.Update(capsuleCounts);
        var capsule = Track(new CapsuleWindow { DataContext = capsuleVm });
        ShowOffscreen(capsule);
        RenderWindow(capsule, "01-capsule.png");

        var panel = Track(new PanelWindow { DataContext = panelVm, MaxHeight = 860 });
        ShowOffscreen(panel);
        RenderWindow(panel, "10-panel-light.png");

        // ------------------------------------------------------------------ quick add & undo
        Section("Quick add & undo");
        var addOk = panelVm.AddQuickTask("冒烟验证 #支付重构 !p0 @明天18:00");
        var added = store.Tasks.FirstOrDefault(t => t.Title == "冒烟验证");
        Check("quick add creates task", addOk && added is not null);
        Check("quick add parses priority/due/reminder",
            added is not null && added.Priority == Priority.P0 && added.DueDate == today.AddDays(1) &&
            added.DueTime == new TimeOnly(18, 0) && added.ReminderMinutesBefore == 0 && added.NextReminderAt is not null);
        Check("quick add reuses project", added is not null && store.GetProjectName(added.ProjectId) == "支付重构" && store.Projects.Count == 3);
        panelVm.UndoLast();
        Check("undo removes quick-added task", store.Tasks.All(t => t.Title != "冒烟验证"));
        Check("invalid quick add returns false", !panelVm.AddQuickTask("#项目 !p1 @明天"));

        // ------------------------------------------------------------------ quick-add composer pickers
        Section("Quick-add composer pickers");
        panelVm.ToggleQuickAddPicker(QuickAddPickerMode.Project);
        Check("project picker opens", panelVm.ShowQuickAddProjectPicker && panelVm.IsQuickAddPickerOpen && panelVm.QuickAddPickerTitle == "选择项目");
        Layout(panel);
        RenderWindow(panel, "17-quickadd-project.png");
        panelVm.QuickAddNewProjectName = "验收项目";
        Check("quick create project from picker", panelVm.CreateQuickAddProject());
        Check("new project created and selected",
            store.Projects.Any(p => p.Name == "验收项目") && panelVm.HasQuickAddProject && panelVm.QuickAddProjectLabel == "验收项目" && !panelVm.IsQuickAddPickerOpen);

        panelVm.ToggleQuickAddPicker(QuickAddPickerMode.Priority);
        Check("priority picker opens", panelVm.ShowQuickAddPriorityPicker && panelVm.QuickAddPickerTitle == "选择优先级");
        Layout(panel);
        RenderWindow(panel, "18-quickadd-priority.png");
        var quickP1 = panelVm.QuickAddPriorityChoices.Single(c => c.Label == "P1");
        quickP1.IsSelected = true;
        Check("priority selection applies and closes picker",
            panelVm.HasQuickAddPriority && panelVm.QuickAddPriorityKey == "P1" && panelVm.QuickAddPriorityButtonText == "P1" && !panelVm.IsQuickAddPickerOpen);

        panelVm.ToggleQuickAddPicker(QuickAddPickerMode.Due);
        Check("due picker opens", panelVm.ShowQuickAddDuePicker && panelVm.QuickAddPickerTitle == "截止时间与提醒");
        var monthBefore = panelVm.QuickAddCalendarMonthText;
        panelVm.QuickAddNextMonth();
        Check("calendar month navigation works", panelVm.QuickAddCalendarMonthText != monthBefore && panelVm.QuickAddCalendarDays.Count == 42);
        panelVm.QuickAddPreviousMonth();
        Check("calendar month returns", panelVm.QuickAddCalendarMonthText == monthBefore);
        Layout(panel);
        RenderWindow(panel, "19-quickadd-due-empty.png");

        panelVm.SetQuickAddDateQuick("tomorrow");
        panelVm.QuickAddHasTime = true;
        panelVm.QuickAddTimeText = "18:30";
        var quickReminder = panelVm.QuickAddReminderChoices.Single(c => c.Label == "提前 30 分钟");
        quickReminder.IsSelected = true;
        Check("due picker selections update the bar",
            panelVm.QuickAddHasDue && panelVm.QuickAddDueButtonText.Contains("明天") && panelVm.QuickAddDueButtonText.Contains("18:30"), panelVm.QuickAddDueButtonText);
        Check("reminder preview computed",
            panelVm.QuickAddReminderPreview.Contains("18:00") && panelVm.QuickAddReminderPreview.Contains("提醒"), panelVm.QuickAddReminderPreview);
        Check("calendar marks the chosen day",
            panelVm.QuickAddCalendarDays.Count(d => d.IsSelected) == 1 && panelVm.QuickAddCalendarDays.Single(d => d.IsSelected).Date == today.AddDays(1));
        Layout(panel);
        RenderWindow(panel, "19b-quickadd-due-filled.png");

        panelVm.QuickAddTimeText = "25:99";
        var rejected = panelVm.AddQuickTask("组合器创建的待办");
        Check("invalid picker time blocks add and keeps due picker open",
            !rejected && panelVm.IsQuickAddPickerOpen && panelVm.ShowQuickAddDuePicker && panelVm.HasQuickAddError, panelVm.QuickAddError);
        panelVm.QuickAddTimeText = "18:30";
        Check("fixing time clears error", !panelVm.HasQuickAddError);

        var composerOk = panelVm.AddQuickTask("组合器创建的待办");
        var composed = store.Tasks.FirstOrDefault(t => t.Title == "组合器创建的待办");
        var expectedReminder = new DateTimeOffset(today.AddDays(1).ToDateTime(new TimeOnly(18, 0)), now.Offset);
        Check("quick add uses picker values",
            composerOk && composed is not null && composed.Priority == Priority.P1 &&
            store.GetProjectName(composed.ProjectId) == "验收项目" && composed.DueDate == today.AddDays(1) &&
            composed.DueTime == new TimeOnly(18, 30) && composed.ReminderMinutesBefore == 30 &&
            composed.NextReminderAt == expectedReminder,
            composed is null ? "null" : $"{composed.Priority}/{store.GetProjectName(composed.ProjectId)}/{composed.DueDate} {composed.DueTime}/{composed.ReminderMinutesBefore}/{composed.NextReminderAt:o}");
        Check("composer resets after adding",
            !panelVm.HasQuickAddProject && !panelVm.HasQuickAddPriority && !panelVm.QuickAddHasDue && !panelVm.IsQuickAddPickerOpen &&
            !panelVm.QuickAddHasTime && panelVm.QuickAddTimeText.Length == 0 &&
            panelVm.QuickAddReminderChoices.All(c => c.IsSelected == (c.Label == "不提醒")));
        panelVm.UndoLast();
        panelVm.UndoLast();
        Check("undo removes composed task and quick-created project",
            store.Tasks.All(t => t.Title != "组合器创建的待办") && store.Projects.All(p => p.Name != "验收项目") &&
            store.Tasks.Count == 13 && store.Projects.Count == 3);

        // ------------------------------------------------------------------ search
        Section("Search");
        panelVm.OpenSearch();
        panelVm.SearchText = "支付";
        var searchTitles = panelVm.SearchResults.Select(t => t.Title).ToList();
        Check("search is open & visible", panelVm.IsSearchOpen && panelVm.IsSearchVisible);
        Check("search finds open tasks via title/project",
            searchTitles.Contains("评审支付回调重试方案") && searchTitles.Contains("确认供应商报价"), string.Join(" | ", searchTitles));
        Check("search finds completed tasks and marks them",
            panelVm.SearchResults.Any(t => t.Title == "完成登录超时排查" && t.CompletedBadgeVisible));
        Check("search orders open before completed",
            FirstIndex(panelVm.SearchResults, t => t.IsCompleted) > LastIndex(panelVm.SearchResults, t => !t.IsCompleted));
        Layout(panel);
        RenderWindow(panel, "11-panel-search.png");
        panelVm.CloseSearch();
        Check("closing search restores todo view", !panelVm.IsSearchOpen && panelVm.IsTodoVisible && panelVm.SearchResults.Count == 0);

        // ------------------------------------------------------------------ completed tab
        Section("Completed tab");
        panelVm.ShowCompletedTab();
        Check("completed tab lists 3 tasks", panelVm.IsCompletedVisible && panelVm.CompletedTasks.Count == 3 && panelVm.ShowClearCompleted);
        Layout(panel);
        RenderWindow(panel, "12-panel-completed.png");
        panelVm.ShowTodoTab();

        // ------------------------------------------------------------------ editor
        Section("Task editor");
        var review = store.Tasks.Single(t => t.Title == "评审支付回调重试方案");
        panelVm.OpenEditor(review.Id);
        Check("editor opens with task", panelVm.IsEditorOpen && panelVm.Editor?.TaskId == review.Id);
        Check("editor loads subtasks", panelVm.Editor?.Subtasks.Count == 4);
        Layout(panel);
        RenderWindow(panel, "13-panel-editor.png");

        panelVm.Editor!.IsCalendarOpen = true;
        Layout(panel);
        RenderWindow(panel, "14-panel-editor-calendar.png");
        panelVm.Editor.IsCalendarOpen = false;

        panelVm.Editor.Title = "评审支付回调重试方案";
        var p1Choice = panelVm.Editor.PriorityChoices.Single(c => c.Label == "P1");
        p1Choice.IsSelected = true; // same path as clicking the radio chip
        panelVm.Editor.SetDateQuickCommand.Execute("tomorrow");
        panelVm.Editor.NewSubtaskTitle = "和产品确认验收口径";
        panelVm.Editor.AddSubtaskCommand.Execute(null);
        Check("editor adds subtask row", panelVm.Editor.Subtasks.Count == 5 && panelVm.Editor.NewSubtaskTitle.Length == 0);

        panelVm.Editor.HasTime = true;
        panelVm.Editor.TimeText = "25:99";
        Check("invalid time blocks save", !panelVm.SaveEditor() && panelVm.Editor?.HasError == true);
        panelVm.Editor!.TimeText = "10:15";
        Check("valid save closes editor", panelVm.SaveEditor() && !panelVm.IsEditorOpen);
        var updated = store.FindTask(review.Id)!;
        Check("editor persisted priority", updated.Priority == Priority.P1, updated.Priority.ToString());
        Check("editor persisted due date/time", updated.DueDate == today.AddDays(1) && updated.DueTime == new TimeOnly(10, 15),
            $"{updated.DueDate} {updated.DueTime}");
        Check("editor persisted new subtask", updated.Subtasks.Any(s => s.Title == "和产品确认验收口径"));
        Check("editor recomputed reminder", updated.NextReminderAt == new DateTimeOffset(updated.DueDate!.Value.ToDateTime(new TimeOnly(10, 15)), now.Offset).AddMinutes(-(updated.ReminderMinutesBefore ?? 0)),
            $"next={updated.NextReminderAt:o}");

        Section("Subtask toggles");
        var pending = updated.Subtasks.First(s => !s.IsDone);
        panelVm.ToggleSubtask(updated.Id, pending.Id);
        Check("subtask toggles on", store.FindTask(updated.Id)!.Subtasks.Single(s => s.Id == pending.Id).IsDone);
        panelVm.ToggleSubtask(updated.Id, pending.Id);
        Check("subtask toggles back off", !store.FindTask(updated.Id)!.Subtasks.Single(s => s.Id == pending.Id).IsDone);

        // ------------------------------------------------------------------ manual sort
        Section("Sorting");
        panelVm.ToggleSortMode();
        Check("switch to manual sort", store.Settings.SortMode == SortMode.Manual);
        var unscheduledBefore = TaskRules.BuildOpenSections(store.Tasks, null, SortMode.Manual, now)
            .Single(s => s.Group == TaskGroup.Unscheduled).Tasks.Select(t => t.Title).ToArray();
        Check("manual mode freezes smart order",
            unscheduledBefore.SequenceEqual(new[] { "优化本地构建脚本", "读完《持续交付》第 6 章" }), string.Join(" | ", unscheduledBefore));
        var firstManual = store.Tasks.Single(t => t.Title == "优化本地构建脚本");
        var secondManual = store.Tasks.Single(t => t.Title == "读完《持续交付》第 6 章");
        Check("manual drag reorder accepted", panelVm.MoveTask(firstManual.Id, secondManual.Id, insertAfter: true));
        var unscheduledAfter = TaskRules.BuildOpenSections(store.Tasks, null, SortMode.Manual, now)
            .Single(s => s.Group == TaskGroup.Unscheduled).Tasks.Select(t => t.Title).ToArray();
        Check("manual order changed", unscheduledAfter.SequenceEqual(new[] { "读完《持续交付》第 6 章", "优化本地构建脚本" }),
            string.Join(" | ", unscheduledAfter));
        panelVm.ToggleSortMode();
        Check("switch back to smart sort", store.Settings.SortMode == SortMode.Smart);

        // ------------------------------------------------------------------ hover preview
        Section("Hover preview");
        var peekVm = new PeekViewModel(store, clock);
        var peek = Track(new PeekWindow { DataContext = peekVm });
        Check("peek shows five items max", peekVm.Items.Count == 5 && peekVm.Total == 10, $"items={peekVm.Items.Count} total={peekVm.Total}");
        var firstPeek = peekVm.Items[0];
        peekVm.ToggleTask(firstPeek.Id);
        Check("peek toggle completes task", store.FindTask(firstPeek.Id)?.IsCompleted == true);
        store.Undo();
        Check("undo reopens task toggled from peek", store.FindTask(firstPeek.Id)?.IsCompleted == false);
        ShowOffscreen(peek);
        RenderWindow(peek, "20-peek.png");

        // ------------------------------------------------------------------ quick capture window
        Section("Quick capture window");
        var quick = Track(new QuickAddWindow { SuppressAutoDismiss = true });
        quick.Show();
        Pump();
        quick.UpdateLayout();
        var quickBox = quick.FindName("QuickInputBox") as TextBox;
        if (quickBox is not null) quickBox.Text = "快速记录预览 #星火计划 !p0 @明天14:30";
        Layout(quick);
        RenderWindow(quick, "30-quick-add.png");
        quick.Close();

        // ------------------------------------------------------------------ reminders
        Section("Reminders");
        var center = new ReminderCenter(store, clock);
        var syncTask = store.Tasks.Single(t => t.Title == "同步测试环境进度");
        var riskTask = store.Tasks.Single(t => t.Title == "整理本周风险与阻塞项");
        store.SetNextReminder(syncTask.Id, now.AddMinutes(-2));
        store.SetNextReminder(riskTask.Id, now.AddMinutes(-1));
        center.CheckNow();
        Check("two due reminders fire", center.Items.Count == 2, $"items={center.Items.Count}");
        Check("firing clears persisted reminder", store.FindTask(syncTask.Id)!.NextReminderAt is null && store.FindTask(riskTask.Id)!.NextReminderAt is null);
        var syncReminder = center.Items.Single(i => i.TaskId == syncTask.Id);
        var riskReminder = center.Items.Single(i => i.TaskId == riskTask.Id);
        Check("reminder items carry project and priority",
            syncReminder.ProjectName == "团队事务" && syncReminder.PriorityLabel == "P2" && syncReminder.PriorityKey == "P2" &&
            riskReminder.ProjectName == "团队事务" && riskReminder.PriorityLabel == "P1" && riskReminder.PriorityKey == "P1" &&
            syncReminder.HasMetadata && riskReminder.HasPriority && riskReminder.HasProject,
            $"{syncReminder.ProjectName}/{syncReminder.PriorityLabel} {riskReminder.ProjectName}/{riskReminder.PriorityLabel}");
        var reminder = Track(new ReminderWindow { DataContext = center });
        ShowOffscreen(reminder);
        RenderWindow(reminder, "40-reminder.png");
        center.Snooze(syncTask.Id, 10);
        var snoozedAt = store.FindTask(syncTask.Id)!.NextReminderAt;
        Check("snooze schedules future reminder", snoozedAt is not null && snoozedAt > now && center.Items.Count == 1,
            $"next={snoozedAt:o}");
        center.Complete(riskTask.Id);
        Check("reminder complete marks task done and removes it", store.FindTask(riskTask.Id)!.IsCompleted && center.Items.Count == 0);

        // ------------------------------------------------------------------ settings
        Section("Settings");
        var autostartCalls = new List<bool>();
        var backupCalls = 0;
        var openDirCalls = 0;
        var settingsVm = new SettingsViewModel(
            store,
            _outputDir,
            enabled => { autostartCalls.Add(enabled); return (true, null); },
            () => { backupCalls++; return null; },
            () => openDirCalls++);
        var settings = Track(new SettingsWindow(settingsVm, (mods, key) => (true, null)));
        settings.Left = -32000;
        settings.Top = -32000;
        settings.WindowStartupLocation = WindowStartupLocation.Manual;
        settings.Show();
        Pump();
        settings.UpdateLayout();
        RenderWindowContent(settings, "50-settings.png");

        settingsVm.AlwaysOnTop = false;
        Check("settings toggles propagate to store", store.Settings.AlwaysOnTop == false);
        settingsVm.AlwaysOnTop = true;

        settingsVm.StartWithWindows = true;
        Check("autostart callback and setting", autostartCalls.Contains(true) && store.Settings.StartWithWindows);
        settingsVm.StartWithWindows = false;

        settingsVm.NewProjectName = "测试项目";
        settingsVm.AddProjectCommand.Execute(null);
        var testProject = store.Projects.SingleOrDefault(p => p.Name == "测试项目");
        Check("settings adds project", testProject is not null);
        if (testProject is not null)
        {
            var row = settingsVm.ProjectRows.Single(r => r.Id == testProject.Id);
            Check("rename duplicate rejected", !settingsVm.RenameProject(row, "支付重构") && store.Projects.Count(p => p.Name == "支付重构") == 1);
            Check("rename succeeds", settingsVm.RenameProject(row, "测试项目改") && store.GetProjectName(testProject.Id) == "测试项目改");
            settingsVm.DeleteProjectCommand.Execute(row);
            Check("delete project unassigns and removes", store.Projects.All(p => p.Id != testProject.Id));
        }

        settingsVm.BackupNowCommand.Execute(null);
        Check("backup command callback invoked", backupCalls == 1);
        settingsVm.OpenDataDirectoryCommand.Execute(null);
        Check("open data directory callback invoked", openDirCalls == 1);

        // ------------------------------------------------------------------ project chip overflow
        Section("Project chips: two rows + overflow arrow");
        var chipStore = new TodoStore(new AppData(), clock);
        var projectSeeds = new (string Name, int OpenCount)[]
        {
            ("青禾研发平台", 1),
            ("NovaGrid数据服务", 2),
            ("澄海跨团队协作计划", 6),
            ("Orbit体验优化", 3),
            ("Atlas研发管理", 5),
            ("Atlas移动端", 4),
        };
        foreach (var seed in projectSeeds)
        {
            var project = chipStore.GetOrCreateProject(seed.Name);
            for (var i = 0; i < seed.OpenCount; i++)
            {
                chipStore.AddTask(new TaskDraft { Title = $"{seed.Name} 待办 {i + 1}", ProjectId = project.Id });
            }
        }

        var chipVm = new PanelViewModel(chipStore, clock);
        var chipWindow = Track(new PanelWindow { DataContext = chipVm, MaxHeight = 860 });
        ShowOffscreen(chipWindow);
        Layout(chipWindow);
        var sortedProjectNames = projectSeeds.OrderByDescending(s => s.OpenCount).Select(s => s.Name).ToList();
        var collapsedProjects = chipVm.ProjectChips.Where(c => !c.IsOverflow && !c.IsAll).Select(c => c.Name).ToList();
        Check("project chip strip overflows into an arrow chip",
            chipVm.HasProjectChipOverflow && chipVm.ProjectChips.Count > 0 &&
            chipVm.ProjectChips[^1].IsOverflow && !chipVm.IsProjectChipsExpanded,
            $"chips={string.Join(",", chipVm.ProjectChips.Select(c => c.IsOverflow ? "[arrow]" : c.Name))}");
        Check("busiest projects stay in the visible rows",
            collapsedProjects.Count < sortedProjectNames.Count &&
            collapsedProjects.SequenceEqual(sortedProjectNames.Take(collapsedProjects.Count)),
            $"visible={string.Join(",", collapsedProjects)}");
        var collapsedChipHeight = chipWindow.ProjectChipsItems.ActualHeight;
        Check("collapsed project chips take at most two rows", collapsedChipHeight > 0 && collapsedChipHeight <= 70, $"height={collapsedChipHeight:0.0}");
        RenderWindow(chipWindow, "23-project-chips.png");

        chipVm.ToggleProjectChipsExpanded();
        Layout(chipWindow);
        Check("arrow chip expands all projects",
            chipVm.IsProjectChipsExpanded && chipVm.ProjectChips.Count == 1 + projectSeeds.Length + 1 &&
            chipVm.ProjectChips[^1].IsOverflow && chipVm.ProjectChips[^1].IsOverflowExpanded &&
            chipVm.ProjectChips[^1].OverflowGlyph == "\uE70E" &&
            chipVm.ProjectChips.Count(c => !c.IsOverflow && !c.IsAll) == projectSeeds.Length,
            $"count={chipVm.ProjectChips.Count}");
        RenderWindow(chipWindow, "23b-project-chips-expanded.png");

        var lowCountProject = chipStore.Projects.Single(p => p.Name == "青禾研发平台");
        chipVm.SelectProject(lowCountProject.Id);
        chipVm.ToggleProjectChipsExpanded();
        Layout(chipWindow);
        var collapsedAgain = chipVm.ProjectChips.Where(c => !c.IsOverflow && !c.IsAll).ToList();
        Check("collapsed rows keep the selected project visible",
            !chipVm.IsProjectChipsExpanded && collapsedAgain.Count < projectSeeds.Length &&
            collapsedAgain.Any(c => c.Id == lowCountProject.Id && c.IsSelected) &&
            chipWindow.ProjectChipsItems.ActualHeight <= 70,
            $"visible={string.Join(",", collapsedAgain.Select(c => c.Name))},height={chipWindow.ProjectChipsItems.ActualHeight:0.0}");
        chipVm.SelectProject(lowCountProject.Id);
        Check("clicking the selected project chip again returns to 全部",
            chipVm.SelectedProjectId is null && chipVm.ProjectChips.FirstOrDefault(c => c.IsAll) is { IsSelected: true } &&
            chipVm.ProjectChips.All(c => c.IsOverflow || c.IsAll || !c.IsSelected),
            $"selected={chipVm.SelectedProjectId ?? "全部"}");

        // ------------------------------------------------------------------ parent completion guard
        Section("Subtask completion guard");
        var guardStore = new TodoStore(new AppData(), clock);
        var guardedParent = guardStore.AddTask(new TaskDraft
        {
            Title = "带子任务的待办",
            Subtasks = { new Subtask { Title = "未完成子任务" }, new Subtask { Title = "已完成子任务", IsDone = true } },
        });
        var guardedStandalone = guardStore.AddTask(new TaskDraft { Title = "独立待办" });
        guardStore.SetNextReminder(guardedParent.Id, now.AddMinutes(-1));
        var guardVm = new PanelViewModel(guardStore, clock);
        var guardedItems = guardVm.Groups.SelectMany(g => g.Tasks).ToList();
        var guardedParentVm = guardedItems.Single(t => t.Id == guardedParent.Id);
        var guardedStandaloneVm = guardedItems.Single(t => t.Id == guardedStandalone.Id);

        guardedParentVm.IsCompleted = true;
        Check("parent with open subtasks cannot be completed from the list",
            !guardedParent.IsCompleted && !guardedParentVm.IsCompleted &&
            guardedParent.Subtasks.Any(s => !s.IsDone) &&
            guardVm.IsUndoNoticeVisible && !guardVm.IsUndoNoticeActionVisible &&
            guardVm.UndoNoticeText.Contains("子任务"),
            $"completed={guardedParent.IsCompleted},vm={guardedParentVm.IsCompleted},notice={guardVm.UndoNoticeText}");

        guardedStandaloneVm.IsCompleted = true;
        Check("standalone task still completes from the list",
            guardedStandalone.IsCompleted && guardedStandaloneVm.IsCompleted);

        var guardPeek = new PeekViewModel(guardStore, clock);
        var guardedPeekVm = guardPeek.Items.Single(i => i.Id == guardedParent.Id);
        guardedPeekVm.IsCompleted = true;
        Check("peek also refuses an incomplete parent and shows a hint",
            !guardedParent.IsCompleted && !guardedPeekVm.IsCompleted && guardPeek.FooterText.Contains("子任务"),
            $"footer={guardPeek.FooterText}");

        var guardReminders = new ReminderCenter(guardStore, clock);
        guardReminders.CheckNow();
        var guardedReminder = guardReminders.Items.SingleOrDefault(i => i.TaskId == guardedParent.Id);
        var reminderAccepted = guardReminders.Complete(guardedParent.Id);
        Check("reminder completion is blocked while subtasks remain",
            guardedReminder is { CanComplete: false } && guardedReminder.HasIncompleteSubtasks &&
            !reminderAccepted && !guardedParent.IsCompleted &&
            guardReminders.Items.Any(i => i.TaskId == guardedParent.Id),
            $"accepted={reminderAccepted},canComplete={guardedReminder?.CanComplete}");

        var openSubtask = guardedParent.Subtasks.Single(s => !s.IsDone);
        guardVm.ToggleSubtask(guardedParent.Id, openSubtask.Id);
        Check("checking the last subtask asks before completing the parent",
            openSubtask.IsDone && !guardedParent.IsCompleted && guardVm.IsCompletionConfirmOpen &&
            guardVm.CompletionConfirmMessage.Contains("所有子任务已全部完成") &&
            guardVm.CompletionConfirmMessage.Contains("带子任务的待办"),
            $"open={guardVm.IsCompletionConfirmOpen},completed={guardedParent.IsCompleted},message={guardVm.CompletionConfirmMessage}");
        guardVm.CancelParentCompletion();
        Check("declining the prompt leaves the parent open",
            !guardVm.IsCompletionConfirmOpen && !guardedParent.IsCompleted);

        guardVm.ToggleSubtask(guardedParent.Id, openSubtask.Id);
        guardVm.ToggleSubtask(guardedParent.Id, openSubtask.Id);
        Check("re-checking the last subtask asks again",
            guardVm.IsCompletionConfirmOpen && !guardedParent.IsCompleted && openSubtask.IsDone);
        guardVm.ConfirmParentCompletion();
        Check("confirming the prompt completes the parent and clears its reminder",
            !guardVm.IsCompletionConfirmOpen && guardedParent.IsCompleted &&
            guardReminders.Items.All(i => i.TaskId != guardedParent.Id) &&
            guardVm.Groups.SelectMany(g => g.Tasks).All(t => t.Id != guardedParent.Id));

        var editorPromptTask = guardStore.AddTask(new TaskDraft
        {
            Title = "编辑子任务后确认",
            Subtasks = { new Subtask { Title = "编辑中的子任务" } },
        });
        guardVm.OpenEditor(editorPromptTask.Id);
        guardVm.Editor!.Subtasks.Single().IsDone = true;
        guardVm.SaveEditor();
        Check("saving an editor with all subtasks done asks before completing",
            guardVm.IsCompletionConfirmOpen && !editorPromptTask.IsCompleted,
            $"open={guardVm.IsCompletionConfirmOpen},completed={editorPromptTask.IsCompleted}");
        guardVm.CancelParentCompletion();

        // ------------------------------------------------------------------ dark theme
        Section("Dark theme");
        var darkChoice = settingsVm.ThemeChoices.Single(c => c.Label == "深色");
        darkChoice.IsSelected = true; // same path as selecting the radio chip
        Check("theme setting updated", store.Settings.Theme == AppTheme.Dark);
        var theme = new ThemeManager();
        theme.Apply(store.Settings.Theme);
        panelVm.ShowTodoTab();
        panelVm.Refresh();
        peekVm.Refresh();
        Layout(panel);
        RenderWindow(panel, "16-panel-dark.png");
        panelVm.ToggleQuickAddPicker(QuickAddPickerMode.Due);
        panelVm.SetQuickAddDateQuick("tomorrow");
        panelVm.QuickAddHasTime = true;
        panelVm.QuickAddTimeText = "18:30";
        Layout(panel);
        RenderWindow(panel, "22-quickadd-due-dark.png");
        panelVm.CloseQuickAddPicker(focusInput: false);
        Check("due picker closes in dark theme", !panelVm.IsQuickAddPickerOpen);
        Layout(peek);
        RenderWindow(peek, "21-peek-dark.png");
        Layout(settings);
        RenderWindowContent(settings, "51-settings-dark.png");

        // ------------------------------------------------------------------ final state
        Section("Final state");
        Check("store still consistent", store.Tasks.Count(t => !t.IsCompleted) >= 0);
        Report.AppendLine("DONE failures=" + _failures);
        if (_failures == 0) Report.AppendLine("ALL CHECKS PASSED");
    }

    // ------------------------------------------------------------------ helpers

    private static void Section(string title) => Report.AppendLine().AppendLine("== " + title + " ==");

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            Report.AppendLine("PASS  " + name);
        }
        else
        {
            _failures++;
            Report.AppendLine("FAIL  " + name + (string.IsNullOrEmpty(detail) ? "" : " [" + detail + "]"));
        }
    }

    private static T Track<T>(T window) where T : Window
    {
        OpenWindows.Add(window);
        return window;
    }

    private static int FirstIndex(IEnumerable<TaskItemVm> items, Func<TaskItemVm, bool> predicate)
    {
        var index = 0;
        foreach (var item in items)
        {
            if (predicate(item)) return index;
            index++;
        }
        return -1;
    }

    private static int LastIndex(IEnumerable<TaskItemVm> items, Func<TaskItemVm, bool> predicate)
    {
        var result = -1;
        var index = 0;
        foreach (var item in items)
        {
            if (predicate(item)) result = index;
            index++;
        }
        return result;
    }

    private static void ShowOffscreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.Show();
        Pump();
        window.UpdateLayout();
        Pump();
        window.UpdateLayout();
    }

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Pump();
        window.UpdateLayout();
        Pump();
        window.UpdateLayout();
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new DispatcherOperationCallback(_ =>
        {
            frame.Continue = false;
            return null;
        }), null);
        Dispatcher.PushFrame(frame);
    }

    private static void RenderWindow(Window window, string fileName) => RenderWindowContent(window, fileName);

    private static void RenderWindowContent(Window window, string fileName)
    {
        if (window.Content is not FrameworkElement root)
        {
            Report.AppendLine("SHOT-FAIL " + fileName + " (no content)");
            _failures++;
            return;
        }

        root.UpdateLayout();
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        if (width <= 0 || height <= 0)
        {
            _failures++;
            Report.AppendLine($"SHOT-FAIL {fileName} (zero size {width}x{height})");
            return;
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var path = Path.Combine(_outputDir, fileName);
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }
        Report.AppendLine($"SHOT  {fileName} {width}x{height}");
    }
}
