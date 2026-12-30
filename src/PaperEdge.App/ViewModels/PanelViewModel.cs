using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Threading;
using PaperEdge.App.Infrastructure;
using PaperEdge.Core;

namespace PaperEdge.App.ViewModels;

public sealed partial class PanelViewModel : ObservableObject
{
    private readonly TodoStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly DispatcherTimer _undoTimer;
    private readonly HashSet<TaskGroup> _collapsedGroups = new();
    private readonly HashSet<string> _expandedSubtaskTasks = new(StringComparer.Ordinal);

    private bool _isCompletedTab;
    private string? _selectedProjectId;
    private bool _isSearchOpen;
    private string _searchText = "";
    private bool _isEditorOpen;
    private TaskEditorVm? _editor;
    private bool _isPinned;
    private bool _hasProjects;
    private bool _isUndoNoticeVisible;
    private bool _isUndoNoticeActionVisible;
    private string _undoNoticeText = "";
    private bool _isCompletionConfirmOpen;
    private string _completionConfirmMessage = "";
    private string? _completionConfirmTaskId;
    private string _dateText = "";
    private string _headerSummaryText = "";
    private string _todoTabText = "待办";
    private string _completedTabText = "已完成";
    private string _sortModeText = "智能排序";
    private string _footerInfoText = "";
    private string _searchEmptyText = "";
    private string _todoEmptyHint = "";

    public PanelViewModel(TodoStore store, Func<DateTimeOffset> clock)
    {
        _store = store;
        _clock = clock;
        _undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _undoTimer.Tick += (_, _) =>
        {
            _undoTimer.Stop();
            IsUndoNoticeVisible = false;
            IsUndoNoticeActionVisible = false;
        };
        // UpcomingCollapsed keeps its historical name in persisted settings; it now controls
        // the "更晚" group.
        if (_store.Settings.UpcomingCollapsed) _collapsedGroups.Add(TaskGroup.Later);
        _quickAddCalendarMonth = FirstOfMonth(TaskRules.Today(_clock()));
        _store.Changed += (_, _) => Refresh();
        Refresh();
    }

    public ObservableCollection<TaskGroupVm> Groups { get; } = new();
    public ObservableCollection<TaskItemVm> CompletedTasks { get; } = new();
    public ObservableCollection<TaskItemVm> SearchResults { get; } = new();
    public ObservableCollection<ProjectChipVm> ProjectChips { get; } = new();

    public event Action? SearchFocusRequested;
    public event Action? EditorFocusRequested;
    public event Action? QuickAddFocusRequested;
    public event Action? CompletionConfirmFocusRequested;

    public TodoStore Store => _store;

    // ------------------------------------------------------------------ properties

    public string DateText { get => _dateText; private set => SetProperty(ref _dateText, value); }
    public string HeaderSummaryText { get => _headerSummaryText; private set => SetProperty(ref _headerSummaryText, value); }
    public string TodoTabText { get => _todoTabText; private set => SetProperty(ref _todoTabText, value); }
    public string CompletedTabText { get => _completedTabText; private set => SetProperty(ref _completedTabText, value); }
    public string SortModeText { get => _sortModeText; private set => SetProperty(ref _sortModeText, value); }
    public string FooterInfoText { get => _footerInfoText; private set => SetProperty(ref _footerInfoText, value); }
    public string SearchEmptyText { get => _searchEmptyText; private set => SetProperty(ref _searchEmptyText, value); }
    public string TodoEmptyHint { get => _todoEmptyHint; private set => SetProperty(ref _todoEmptyHint, value); }

    public bool HasProjects { get => _hasProjects; private set => SetProperty(ref _hasProjects, value); }

    public bool IsCompletedTab
    {
        get => _isCompletedTab;
        private set
        {
            if (SetProperty(ref _isCompletedTab, value)) OnPropertyChanged(nameof(IsTodoTab));
        }
    }

    public bool IsTodoTab => !_isCompletedTab;

    public string? SelectedProjectId => _selectedProjectId;

    public bool IsSearchOpen
    {
        get => _isSearchOpen;
        private set
        {
            if (SetProperty(ref _isSearchOpen, value))
            {
                OnPropertyChanged(nameof(ShowMainInputs));
                OnPropertyChanged(nameof(ShowSearchRow));
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value ?? "")) return;
            if (IsSearchOpen) Refresh();
        }
    }

    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        private set
        {
            if (SetProperty(ref _isEditorOpen, value))
            {
                OnPropertyChanged(nameof(CanAutoCollapse));
                OnPropertyChanged(nameof(ShowEditor));
            }
        }
    }

    public TaskEditorVm? Editor
    {
        get => _editor;
        private set => SetProperty(ref _editor, value);
    }

    public bool IsPinned
    {
        get => _isPinned;
        private set
        {
            if (SetProperty(ref _isPinned, value))
            {
                OnPropertyChanged(nameof(CanAutoCollapse));
                OnPropertyChanged(nameof(PinGlyph));
            }
        }
    }

    public bool CanAutoCollapse => !IsEditorOpen && !IsCompletionConfirmOpen && !IsPinned && _store.Settings.AutoCollapsePanel;

    public bool IsUndoNoticeVisible
    {
        get => _isUndoNoticeVisible;
        private set => SetProperty(ref _isUndoNoticeVisible, value);
    }

    public string UndoNoticeText
    {
        get => _undoNoticeText;
        private set => SetProperty(ref _undoNoticeText, value);
    }

    /// <summary>Whether the notice carries an undo action (hidden for plain hints).</summary>
    public bool IsUndoNoticeActionVisible
    {
        get => _isUndoNoticeActionVisible;
        private set => SetProperty(ref _isUndoNoticeActionVisible, value);
    }

    /// <summary>True while the "all subtasks are done, complete the parent?" prompt is open.</summary>
    public bool IsCompletionConfirmOpen
    {
        get => _isCompletionConfirmOpen;
        private set => SetProperty(ref _isCompletionConfirmOpen, value);
    }

    public string CompletionConfirmMessage
    {
        get => _completionConfirmMessage;
        private set => SetProperty(ref _completionConfirmMessage, value);
    }

    public bool ShowMainInputs => !IsSearchOpen;
    public bool ShowSearchRow => IsSearchOpen;
    public bool ShowProjectStrip => HasProjects && !IsSearchOpen;
    public bool ShowClearCompleted => IsCompletedVisible && CompletedTasks.Count > 0;
    public bool ShowEditor => IsEditorOpen;
    public string PinGlyph => IsPinned ? "\uE77A" : "\uE718";

    public bool IsTodoVisible => !IsSearchOpen && !IsCompletedTab;
    public bool IsCompletedVisible => !IsSearchOpen && IsCompletedTab;
    public bool IsSearchVisible => IsSearchOpen;
    public bool IsTodoEmpty => IsTodoVisible && Groups.Count == 0;
    public bool IsCompletedEmpty => IsCompletedVisible && CompletedTasks.Count == 0;
    public bool IsSearchEmpty => IsSearchVisible && SearchResults.Count == 0;

    // ------------------------------------------------------------------ refresh

    public void Refresh()
    {
        var now = _clock();
        var settings = _store.Settings;

        ValidateCompletionConfirm();

        if (_selectedProjectId is not null && _store.Projects.All(p => p.Id != _selectedProjectId))
        {
            _selectedProjectId = null;
        }

        DateText = $"{now.Month}月{now.Day}日 {TaskRules.WeekdayName(now.DayOfWeek)}";

        var projectLookup = _store.Projects
            .GroupBy(p => p.Id)
            .ToDictionary(g => g.Key, g => g.First());

        HasProjects = _store.Projects.Count > 0;
        RebuildProjectChips();

        var counts = TaskRules.CountActive(_store.Tasks, _selectedProjectId, now);
        var openCount = _store.Tasks.Count(t => !t.IsCompleted && (_selectedProjectId is null || t.ProjectId == _selectedProjectId));
        var completedCount = _store.Tasks.Count(t => t.IsCompleted && (_selectedProjectId is null || t.ProjectId == _selectedProjectId));
        HeaderSummaryText = BuildHeaderSummary(counts);
        TodoTabText = $"待办 {openCount}";
        CompletedTabText = $"已完成 {completedCount}";

        Groups.Clear();
        var canDrag = settings.SortMode == SortMode.Manual;
        foreach (var section in TaskRules.BuildOpenSections(_store.Tasks, _selectedProjectId, settings.SortMode, now))
        {
            var items = section.Tasks
                .Select(task => CreateTaskVm(task, projectLookup, now, allowSubtaskExpansion: true, showCompletedBadge: false, canDrag: canDrag))
                .ToList();
            Groups.Add(new TaskGroupVm(section.Group, section.Title, items, _collapsedGroups.Contains(section.Group)));
        }

        CompletedTasks.Clear();
        foreach (var task in TaskRules.GetCompleted(_store.Tasks, _selectedProjectId))
        {
            CompletedTasks.Add(CreateTaskVm(task, projectLookup, now, allowSubtaskExpansion: false, showCompletedBadge: false, canDrag: false));
        }

        SearchResults.Clear();
        var searchCount = 0;
        if (IsSearchOpen && !string.IsNullOrWhiteSpace(SearchText))
        {
            var projectNames = _store.Projects
                .GroupBy(p => p.Id)
                .ToDictionary(g => g.Key, g => g.First().Name);
            var results = TodoSearch.Search(_store.Tasks, projectNames, SearchText, now);
            foreach (var task in results.Open)
            {
                SearchResults.Add(CreateTaskVm(task, projectLookup, now, allowSubtaskExpansion: false, showCompletedBadge: false, canDrag: false));
            }
            foreach (var task in results.Completed)
            {
                SearchResults.Add(CreateTaskVm(task, projectLookup, now, allowSubtaskExpansion: false, showCompletedBadge: true, canDrag: false));
            }
            searchCount = results.Total;
        }

        SortModeText = settings.SortMode == SortMode.Manual ? "手动排序" : "智能排序";
        FooterInfoText = IsSearchOpen
            ? $"{searchCount} 项结果"
            : IsCompletedTab
                ? $"{completedCount} 项已完成"
                : $"{openCount} 项待办";

        SearchEmptyText = string.IsNullOrWhiteSpace(SearchText)
            ? "输入关键词，搜索标题、备注、项目和子任务。"
            : "没有找到匹配的待办。";

        TodoEmptyHint = _selectedProjectId is null
            ? "输入一条待办开始，或按快捷键随时速记。"
            : $"「{_store.GetProjectName(_selectedProjectId)}」下没有待办，输入一条开始吧。";

        RefreshQuickAddComposer();

        OnPropertyChanged(nameof(IsTodoVisible));
        OnPropertyChanged(nameof(IsCompletedVisible));
        OnPropertyChanged(nameof(IsSearchVisible));
        OnPropertyChanged(nameof(IsTodoEmpty));
        OnPropertyChanged(nameof(IsCompletedEmpty));
        OnPropertyChanged(nameof(IsSearchEmpty));
        OnPropertyChanged(nameof(ShowMainInputs));
        OnPropertyChanged(nameof(ShowSearchRow));
        OnPropertyChanged(nameof(ShowProjectStrip));
        OnPropertyChanged(nameof(ShowClearCompleted));
        OnPropertyChanged(nameof(CanAutoCollapse));
    }

    private static string BuildHeaderSummary(OpenCounts counts)
    {
        if (counts.Total == 0) return "今天没有到期事项";
        var parts = new List<string>();
        if (counts.Overdue > 0) parts.Add($"逾期 {counts.Overdue}");
        if (counts.Today > 0) parts.Add($"今天 {counts.Today}");
        return string.Join(" · ", parts);
    }

    private TaskItemVm CreateTaskVm(
        TodoItem task,
        IReadOnlyDictionary<string, Project> projectLookup,
        DateTimeOffset now,
        bool allowSubtaskExpansion,
        bool showCompletedBadge,
        bool canDrag)
    {
        Project? project = null;
        if (task.ProjectId is not null) projectLookup.TryGetValue(task.ProjectId, out project);
        var expanded = _expandedSubtaskTasks.Contains(task.Id);
        var vm = new TaskItemVm(task, project, now, allowSubtaskExpansion, showCompletedBadge, expanded, canDrag);
        vm.ToggleCompletedRequested = item =>
        {
            var current = _store.FindTask(item.Id);
            if (current is null) return false;

            var accepted = _store.SetCompleted(item.Id, item.IsCompleted);
            if (!accepted && item.IsCompleted)
            {
                var remaining = current.Subtasks.Count(s => !s.IsDone);
                if (remaining > 0)
                {
                    ShowNotice($"还有 {remaining} 个子任务未完成，请先完成子任务", allowUndo: false);
                }
            }
            return accepted;
        };
        foreach (var subtaskVm in vm.Subtasks)
        {
            subtaskVm.ToggleRequested = subtask => ChangeSubtaskDone(subtask.TaskId, subtask.Id, subtask.IsDone);
        }
        return vm;
    }

    // ------------------------------------------------------------------ tabs / filters / search

    public void ShowTodoTab()
    {
        if (IsSearchOpen) CloseSearch();
        if (!IsCompletedTab && !IsSearchOpen) return;
        IsCompletedTab = false;
        Refresh();
    }

    public void ShowCompletedTab()
    {
        if (IsSearchOpen) CloseSearch();
        if (IsCompletedTab && !IsSearchOpen) return;
        IsCompletedTab = true;
        Refresh();
    }

    public void SelectProject(string? projectId)
    {
        if (projectId is not null && _store.Projects.All(p => p.Id != projectId)) return;

        // Clicking the already-selected project chip again clears the filter (back to 全部).
        var next = projectId is not null && string.Equals(_selectedProjectId, projectId, StringComparison.Ordinal)
            ? null
            : projectId;
        if (_selectedProjectId == next) return;
        _selectedProjectId = next;
        Refresh();
    }

    public void OpenSearch()
    {
        if (IsSearchOpen) return;
        CloseQuickAddPicker(focusInput: false);
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        IsSearchOpen = true;
        Refresh();
        SearchFocusRequested?.Invoke();
    }

    public void CloseSearch()
    {
        if (!IsSearchOpen) return;
        IsSearchOpen = false;
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        Refresh();
        QuickAddFocusRequested?.Invoke();
    }

    // ------------------------------------------------------------------ task actions

    public bool AddQuickTask(string input) => AddQuickTaskWithComposer(input);

    public void ToggleTask(string taskId)
    {
        var task = _store.FindTask(taskId);
        if (task is null) return;
        var target = !task.IsCompleted;
        var accepted = _store.SetCompleted(taskId, target);
        if (!accepted && target)
        {
            var remaining = task.Subtasks.Count(s => !s.IsDone);
            if (remaining > 0)
            {
                ShowNotice($"还有 {remaining} 个子任务未完成，请先完成子任务", allowUndo: false);
            }
        }
    }

    public void ToggleSubtask(string taskId, string subtaskId)
    {
        var task = _store.FindTask(taskId);
        var subtask = task?.Subtasks.FirstOrDefault(s => s.Id == subtaskId);
        if (task is null || subtask is null) return;
        ChangeSubtaskDone(taskId, subtaskId, !subtask.IsDone);
    }

    /// <summary>
    /// Applies a subtask checkbox change. Checking the last open subtask no longer completes
    /// the parent silently: it opens the completion confirmation prompt instead.
    /// </summary>
    private void ChangeSubtaskDone(string taskId, string subtaskId, bool done)
    {
        var task = _store.FindTask(taskId);
        var subtask = task?.Subtasks.FirstOrDefault(s => s.Id == subtaskId);
        if (task is null || subtask is null) return;

        var wasCompleted = task.IsCompleted;
        if (!_store.SetSubtaskDone(taskId, subtaskId, done)) return;

        var updated = _store.FindTask(taskId);
        if (done && !wasCompleted && updated is { IsCompleted: false } &&
            updated.Subtasks.Count > 0 && updated.Subtasks.All(s => s.IsDone))
        {
            RequestParentCompletionConfirm(updated.Id, updated.Title);
        }
    }

    private void RequestParentCompletionConfirm(string taskId, string title)
    {
        _completionConfirmTaskId = taskId;
        CompletionConfirmMessage = $"「{Shorten(title, 24)}」下的所有子任务已全部完成，是否将该待办标记为完成？";
        IsCompletionConfirmOpen = true;
        CompletionConfirmFocusRequested?.Invoke();
    }

    public void ConfirmParentCompletion()
    {
        var taskId = _completionConfirmTaskId;
        CloseCompletionConfirm(focusQuickAdd: false);
        if (taskId is not null) _store.SetCompleted(taskId, true);
        QuickAddFocusRequested?.Invoke();
    }

    public void CancelParentCompletion() => CloseCompletionConfirm(focusQuickAdd: true);

    private void CloseCompletionConfirm(bool focusQuickAdd)
    {
        _completionConfirmTaskId = null;
        IsCompletionConfirmOpen = false;
        if (focusQuickAdd) QuickAddFocusRequested?.Invoke();
    }

    private void ValidateCompletionConfirm()
    {
        if (!IsCompletionConfirmOpen) return;
        var pending = _completionConfirmTaskId is null ? null : _store.FindTask(_completionConfirmTaskId);
        if (pending is null || pending.IsCompleted || pending.Subtasks.Count == 0 || pending.Subtasks.Any(s => !s.IsDone))
        {
            CloseCompletionConfirm(focusQuickAdd: false);
        }
    }

    public void ToggleStar(string taskId) => _store.ToggleStar(taskId);

    public void DeleteTask(string taskId)
    {
        var task = _store.FindTask(taskId);
        if (task is null) return;
        var title = task.Title;
        if (_store.DeleteTask(taskId))
        {
            ShowUndoNotice($"已删除「{Shorten(title, 16)}」");
        }
    }

    public void ClearCompleted()
    {
        var removed = _store.ClearCompleted(_selectedProjectId);
        if (removed > 0) ShowUndoNotice($"已清空 {removed} 项已完成");
    }

    public void UndoLast()
    {
        if (!_store.CanUndo) return;
        if (_store.Undo())
        {
            HideUndoNotice();
            _expandedSubtaskTasks.Clear();
        }
    }

    private void ShowUndoNotice(string text) => ShowNotice(text, allowUndo: true);

    private void ShowNotice(string text, bool allowUndo)
    {
        UndoNoticeText = text;
        IsUndoNoticeActionVisible = allowUndo;
        IsUndoNoticeVisible = true;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    public void HideUndoNotice()
    {
        _undoTimer.Stop();
        IsUndoNoticeVisible = false;
        IsUndoNoticeActionVisible = false;
    }

    private static string Shorten(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    // ------------------------------------------------------------------ grouping / sorting

    public void ToggleGroup(TaskGroup group)
    {
        bool collapsed;
        if (_collapsedGroups.Contains(group))
        {
            _collapsedGroups.Remove(group);
            collapsed = false;
        }
        else
        {
            _collapsedGroups.Add(group);
            collapsed = true;
        }

        if (group == TaskGroup.Later)
        {
            _store.UpdateSettings(s => s.UpcomingCollapsed = collapsed); // raises Changed -> Refresh
        }
        else
        {
            Refresh();
        }
    }

    public void ToggleSortMode()
    {
        var next = _store.Settings.SortMode == SortMode.Smart ? SortMode.Manual : SortMode.Smart;
        _store.SetSortMode(next);
    }

    public bool MoveTask(string movedId, string targetId, bool insertAfter)
    {
        return _store.MoveTask(movedId, targetId, insertAfter);
    }

    public void ToggleSubtaskExpansion(string taskId)
    {
        if (_expandedSubtaskTasks.Contains(taskId)) _expandedSubtaskTasks.Remove(taskId);
        else _expandedSubtaskTasks.Add(taskId);
        Refresh();
    }

    // ------------------------------------------------------------------ pin / editor / close

    public void TogglePin() => IsPinned = !IsPinned;

    public void OpenEditor(string taskId)
    {
        var task = _store.FindTask(taskId);
        if (task is null) return;
        CloseQuickAddPicker(focusInput: false);
        Editor = new TaskEditorVm(task, _store, _clock);
        IsEditorOpen = true;
        EditorFocusRequested?.Invoke();
    }

    public void CancelEditor()
    {
        if (!IsEditorOpen) return;
        IsEditorOpen = false;
        Editor = null;
        QuickAddFocusRequested?.Invoke();
    }

    public bool SaveEditor()
    {
        if (Editor is null) return false;
        if (!Editor.TryBuildDraft(out var draft, out _)) return false;

        var taskId = Editor.TaskId;
        var wasCompleted = _store.FindTask(taskId)?.IsCompleted ?? false;
        bool changed;
        try
        {
            changed = _store.UpdateTask(taskId, draft);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Editor.SetError(ex.Message);
            return false;
        }

        var updated = _store.FindTask(taskId);
        var shouldConfirm = changed && !wasCompleted && updated is { IsCompleted: false } &&
                            updated.Subtasks.Count > 0 && updated.Subtasks.All(s => s.IsDone);

        IsEditorOpen = false;
        Editor = null;
        if (shouldConfirm && updated is not null)
        {
            RequestParentCompletionConfirm(updated.Id, updated.Title);
        }
        else
        {
            QuickAddFocusRequested?.Invoke();
        }
        return true;
    }

    /// <summary>Clears transient state before the panel is hidden. The selected project filter is kept.</summary>
    public void ResetForClose()
    {
        if (!IsSearchOpen && !IsEditorOpen && !IsCompletionConfirmOpen && !IsPinned && !IsCompletedTab && !IsUndoNoticeVisible && !IsQuickAddPickerOpen) return;
        _undoTimer.Stop();
        _undoNoticeVisibleFieldReset();
        CloseCompletionConfirm(focusQuickAdd: false);
        CloseQuickAddPicker(focusInput: false);
        IsSearchOpen = false;
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        IsEditorOpen = false;
        Editor = null;
        IsPinned = false;
        IsCompletedTab = false;
        Refresh();
    }

    private void _undoNoticeVisibleFieldReset()
    {
        _isUndoNoticeVisible = false;
        _isUndoNoticeActionVisible = false;
        OnPropertyChanged(nameof(IsUndoNoticeVisible));
        OnPropertyChanged(nameof(IsUndoNoticeActionVisible));
    }
}
