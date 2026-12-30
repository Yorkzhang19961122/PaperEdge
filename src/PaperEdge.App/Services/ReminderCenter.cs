using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media;
using PaperEdge.App.ViewModels;
using PaperEdge.Core;

namespace PaperEdge.App.Services;

public sealed class ReminderItemVm
{
    public ReminderItemVm(
        string taskId,
        string title,
        string dueText,
        string projectName = "",
        Brush? projectBrush = null,
        string priorityLabel = "",
        string priorityKey = "None",
        string projectColor = "",
        int incompleteSubtaskCount = 0)
    {
        TaskId = taskId;
        Title = title;
        DueText = dueText;
        ProjectName = projectName;
        ProjectBrush = projectBrush;
        PriorityLabel = priorityLabel;
        PriorityKey = priorityKey;
        ProjectColor = projectColor;
        IncompleteSubtaskCount = incompleteSubtaskCount;
    }

    public string TaskId { get; }
    public string Title { get; }
    public string DueText { get; }
    public string ProjectName { get; }
    public Brush? ProjectBrush { get; }
    public string ProjectColor { get; }
    public string PriorityLabel { get; }
    public string PriorityKey { get; }
    public int IncompleteSubtaskCount { get; }
    public bool HasProject => !string.IsNullOrEmpty(ProjectName);
    public bool HasPriority => !string.IsNullOrEmpty(PriorityLabel);
    public bool HasMetadata => HasProject || HasPriority;
    public bool CanComplete => IncompleteSubtaskCount == 0;
    public bool HasIncompleteSubtasks => IncompleteSubtaskCount > 0;
    public string CompletionHint => IncompleteSubtaskCount == 0 ? "" : $"还有 {IncompleteSubtaskCount} 个子任务未完成，完成子任务后可关闭待办";
}

/// <summary>
/// Owns the queue of fired reminders. Firing a reminder clears NextReminderAt (so it is not
/// repeated) and moves the task into the visible notification list. Snoozing schedules a new
/// absolute reminder; completing or dismissing simply removes it from the queue.
/// </summary>
public sealed class ReminderCenter
{
    private readonly TodoStore _store;
    private readonly Func<DateTimeOffset> _clock;

    public ReminderCenter(TodoStore store, Func<DateTimeOffset> clock)
    {
        _store = store;
        _clock = clock;
        _store.Changed += OnStoreChanged;
    }

    public ObservableCollection<ReminderItemVm> Items { get; } = new();

    /// <summary>Raised when the visible queue changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when at least one new reminder was added by CheckNow.</summary>
    public event EventHandler? AlertRequested;

    /// <summary>Called by the timer, at startup, and after resume from sleep.</summary>
    public void CheckNow()
    {
        if (!_store.Settings.RemindersEnabled) return;

        var now = _clock();
        var due = _store.Tasks
            .Where(t => !t.IsCompleted && t.NextReminderAt is { } at && at <= now &&
                        Items.All(i => !string.Equals(i.TaskId, t.Id, StringComparison.Ordinal)))
            .ToList();
        if (due.Count == 0) return;

        foreach (var task in due)
        {
            _store.SetNextReminder(task.Id, null);
        }

        var added = false;
        foreach (var task in due)
        {
            if (task.IsCompleted) continue;
            if (Items.Any(i => string.Equals(i.TaskId, task.Id, StringComparison.Ordinal))) continue;
            Items.Add(CreateItem(task, now));
            added = true;
        }

        if (added)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            AlertRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Completes the task and removes its reminder; blocked while subtasks remain open.</summary>
    public bool Complete(string taskId)
    {
        var task = _store.FindTask(taskId);
        if (task is null)
        {
            RemoveItem(taskId);
            return false;
        }
        if (task.IsCompleted)
        {
            RemoveItem(taskId);
            return true;
        }
        if (!_store.SetCompleted(taskId, true)) return false;
        RemoveItem(taskId);
        return true;
    }

    public void Snooze(string taskId, int minutes)
    {
        RemoveItem(taskId);
        _store.SetNextReminder(taskId, _clock().AddMinutes(minutes));
    }

    public void Dismiss(string taskId)
    {
        RemoveItem(taskId);
    }

    public void DismissAll()
    {
        if (Items.Count == 0) return;
        Items.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveItem(string taskId)
    {
        var index = -1;
        for (var i = 0; i < Items.Count; i++)
        {
            if (string.Equals(Items[i].TaskId, taskId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        if (index < 0) return;
        Items.RemoveAt(index);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (Items.Count == 0) return;
        var now = _clock();
        var changed = false;
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            var item = Items[i];
            var task = _store.FindTask(item.TaskId);
            if (task is null || task.IsCompleted)
            {
                Items.RemoveAt(i);
                changed = true;
                continue;
            }

            var refreshed = CreateItem(task, now);
            if (refreshed.Title != item.Title || refreshed.DueText != item.DueText ||
                refreshed.ProjectName != item.ProjectName || refreshed.ProjectColor != item.ProjectColor ||
                refreshed.PriorityKey != item.PriorityKey ||
                refreshed.IncompleteSubtaskCount != item.IncompleteSubtaskCount)
            {
                Items[i] = refreshed;
                changed = true;
            }
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    private ReminderItemVm CreateItem(TodoItem task, DateTimeOffset now)
    {
        var due = TaskRules.FormatDue(task, now);
        if (due.Length == 0) due = "到点提醒";
        var project = task.ProjectId is null ? null : _store.FindProject(task.ProjectId);
        return new ReminderItemVm(
            task.Id,
            task.Title,
            due,
            project?.Name ?? "",
            project is null ? null : UiBrushes.FromHex(project.Color),
            TaskRules.PriorityLabel(task.Priority),
            task.Priority.ToString(),
            project?.Color ?? "",
            task.Subtasks.Count(s => !s.IsDone));
    }
}
