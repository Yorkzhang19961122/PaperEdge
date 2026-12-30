using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using PaperEdge.App.Infrastructure;
using PaperEdge.Core;

namespace PaperEdge.App.ViewModels;

internal static class UiBrushes
{
    public static Brush Resource(string key)
        => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static Brush FromHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return Resource("TextMuted");
        try
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            if (brush.CanFreeze) brush.Freeze();
            return brush;
        }
        catch
        {
            return Resource("TextMuted");
        }
    }
}

public sealed class SubtaskVm : ObservableObject
{
    private bool _isDone;

    public SubtaskVm(string taskId, Subtask subtask)
    {
        TaskId = taskId;
        Id = subtask.Id;
        Title = subtask.Title;
        _isDone = subtask.IsDone;
    }

    public string TaskId { get; }
    public string Id { get; }
    public string Title { get; }

    /// <summary>Two-way binding source. Mouse, keyboard and UI Automation all end up here.</summary>
    public bool IsDone
    {
        get => _isDone;
        set
        {
            if (_isDone == value) return;
            _isDone = value;
            OnPropertyChanged();
            ToggleRequested?.Invoke(this);
        }
    }

    public Action<SubtaskVm>? ToggleRequested { get; set; }
}

public sealed class TaskItemVm : ObservableObject
{
    private bool _isCompleted;

    public TaskItemVm(
        TodoItem task,
        Project? project,
        DateTimeOffset now,
        bool allowSubtaskExpansion = false,
        bool showCompletedBadge = false,
        bool subtasksExpanded = false,
        bool canDrag = false)
    {
        Id = task.Id;
        Title = task.Title;
        _isCompleted = task.IsCompleted;
        IsStarred = task.IsStarred;
        Priority = task.Priority;
        PriorityKey = task.Priority.ToString();
        PriorityLabel = TaskRules.PriorityLabel(task.Priority);
        HasPriority = task.Priority != Priority.None;
        DueText = TaskRules.FormatDue(task, now);
        HasDue = task.DueDate is not null;
        IsOverdue = !task.IsCompleted && TaskRules.IsOverdue(task, now);
        IsDueToday = !task.IsCompleted && task.DueDate == TaskRules.Today(now);
        DueTone = !HasDue ? "none" : IsOverdue ? "overdue" : IsDueToday ? "today" : "normal";
        ProjectName = project?.Name;
        HasProject = project is not null;
        ProjectBrush = project is not null ? UiBrushes.FromHex(project.Color) : null;
        HasNotes = !string.IsNullOrWhiteSpace(task.Notes);
        Subtasks = task.Subtasks
            .Select(s => new SubtaskVm(task.Id, s))
            .ToList();
        HasSubtasks = task.Subtasks.Count > 0;
        CompletedSubtaskCount = task.Subtasks.Count(s => s.IsDone);
        SubtaskProgressText = HasSubtasks ? $"{CompletedSubtaskCount}/{task.Subtasks.Count}" : "";
        ShowSubtaskExpander = HasSubtasks && allowSubtaskExpansion;
        IsSubtasksExpanded = ShowSubtaskExpander && subtasksExpanded;
        ShowSubtasks = IsSubtasksExpanded;
        CompletedBadgeVisible = showCompletedBadge && IsCompleted;
        CanDrag = canDrag;
        StarGlyph = IsStarred ? "\uE735" : "\uE734";
    }

    public string Id { get; }
    public string Title { get; }

    /// <summary>
    /// Two-way binding source. Setting it requests the store to apply the new state; if the
    /// store rejects the change (for example, a parent with open subtasks), the checkbox
    /// reverts to the previous value.
    /// </summary>
    public bool IsCompleted
    {
        get => _isCompleted;
        set
        {
            if (_isCompleted == value) return;
            _isCompleted = value;
            OnPropertyChanged();
            var accepted = ToggleCompletedRequested?.Invoke(this) ?? false;
            if (!accepted && _isCompleted == value)
            {
                _isCompleted = !value;
                OnPropertyChanged();
            }
        }
    }

    public Func<TaskItemVm, bool>? ToggleCompletedRequested { get; set; }

    public bool IsStarred { get; }
    public Priority Priority { get; }
    public string PriorityKey { get; }
    public string PriorityLabel { get; }
    public bool HasPriority { get; }
    public string DueText { get; }
    public bool HasDue { get; }
    public bool IsOverdue { get; }
    public bool IsDueToday { get; }
    public string DueTone { get; }
    public string? ProjectName { get; }
    public bool HasProject { get; }
    public Brush? ProjectBrush { get; }
    public bool HasNotes { get; }
    public IReadOnlyList<SubtaskVm> Subtasks { get; }
    public bool HasSubtasks { get; }
    public int CompletedSubtaskCount { get; }
    public string SubtaskProgressText { get; }
    public bool ShowSubtaskExpander { get; }
    public bool IsSubtasksExpanded { get; }
    public bool ShowSubtasks { get; }
    public bool CompletedBadgeVisible { get; }
    public bool CanDrag { get; }
    public string StarGlyph { get; }
}

public sealed class TaskGroupVm
{
    public TaskGroupVm(TaskGroup group, string title, IReadOnlyList<TaskItemVm> tasks, bool isCollapsed)
    {
        Group = group;
        Title = title;
        Tasks = new ObservableCollection<TaskItemVm>(tasks);
        Count = tasks.Count;
        IsCollapsed = isCollapsed;
        AccentBrush = group switch
        {
            TaskGroup.Overdue => UiBrushes.Resource("Danger"),
            TaskGroup.Today => UiBrushes.Resource("Accent"),
            TaskGroup.Starred => UiBrushes.Resource("Gold"),
            _ => UiBrushes.Resource("TextMuted"),
        };
    }

    public TaskGroup Group { get; }
    public string Title { get; }
    public int Count { get; }
    public bool IsCollapsed { get; }
    public Brush AccentBrush { get; }
    public string ChevronGlyph => IsCollapsed ? "\uE76C" : "\uE70D";
    public ObservableCollection<TaskItemVm> Tasks { get; }
}

public sealed class ProjectChipVm
{
    public ProjectChipVm(
        string? id,
        string name,
        bool isAll,
        bool isSelected,
        Brush dotBrush,
        bool isOverflow = false,
        bool isOverflowExpanded = false)
    {
        Id = id;
        Name = name;
        IsAll = isAll;
        IsSelected = isSelected;
        DotBrush = dotBrush;
        IsOverflow = isOverflow;
        IsOverflowExpanded = isOverflowExpanded;
    }

    public string? Id { get; }
    public string Name { get; }
    public bool IsAll { get; }
    public bool IsSelected { get; }
    public Brush DotBrush { get; }
    public bool IsOverflow { get; }
    public bool IsOverflowExpanded { get; }
    // Segoe MDL2 Assets: E70D = ChevronDown (expand), E70E = ChevronUp (collapse).
    public string OverflowGlyph => IsOverflowExpanded ? "\uE70E" : "\uE70D";
    public string AccessibleName => IsOverflow
        ? (IsOverflowExpanded ? "收起项目筛选列表" : "展开全部项目")
        : $"按项目筛选：{Name}";
}

public sealed class CapsuleViewModel : ObservableObject
{
    private int _count;
    private int _overdueCount;
    private int _todayCount;
    private bool _hasOverdue;
    private bool _isZero = true;

    public int Count
    {
        get => _count;
        private set => SetProperty(ref _count, value);
    }

    public bool HasOverdue
    {
        get => _hasOverdue;
        private set => SetProperty(ref _hasOverdue, value);
    }

    public bool IsZero
    {
        get => _isZero;
        private set => SetProperty(ref _isZero, value);
    }

    public void Update(OpenCounts counts)
    {
        _overdueCount = counts.Overdue;
        _todayCount = counts.Today;
        Count = counts.Total;
        HasOverdue = counts.Overdue > 0;
        IsZero = counts.Total == 0;
        OnPropertyChanged(nameof(AccessibleName));
    }

    public string AccessibleName => $"打开待办：逾期 {_overdueCount} 项，今天 {_todayCount} 项";
}
