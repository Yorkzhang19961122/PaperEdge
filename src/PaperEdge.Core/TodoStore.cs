using System.Text.Json;

namespace PaperEdge.Core;

/// <summary>
/// Single in-memory source of truth for tasks, projects and settings.
/// Every task/project mutation is undoable via JSON snapshots (cheap at personal-todo scale).
/// Settings changes are persisted but excluded from the undo stack.
/// </summary>
public sealed class TodoStore
{
    public const int MaxUndo = 25;
    public const int MaxTitleLength = 300;
    public const int MaxNotesLength = 5000;
    public const int MaxSubtaskLength = 200;
    public const int MaxProjectNameLength = 40;
    public const int MaxReminderMinutes = 30 * 24 * 60;

    public static readonly string[] ProjectPalette =
    {
        "#B56A4C", "#7C8C5C", "#4F7C8A", "#7B6C9E",
        "#C29A4B", "#9A6B7B", "#6B7C93", "#8A7E6B",
    };

    private readonly Func<DateTimeOffset> _clock;
    private readonly List<UndoEntry> _undo = new();

    public TodoStore(AppData data, Func<DateTimeOffset>? clock = null)
    {
        Data = data ?? new AppData();
        _clock = clock ?? (() => DateTimeOffset.Now);
        NormalizeData(Data);
    }

    public AppData Data { get; }
    public AppSettings Settings => Data.Settings;
    public IReadOnlyList<TodoItem> Tasks => Data.Tasks;
    public IReadOnlyList<Project> Projects => Data.Projects;

    /// <summary>Raised after any task, project or setting change.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised whenever the data file should be written.</summary>
    public event EventHandler? SaveRequested;

    /// <summary>Raised only when settings changed; used by the host to apply theme/hotkey/etc.</summary>
    public event EventHandler? SettingsChanged;

    public bool CanUndo => _undo.Count > 0;
    public int UndoCount => _undo.Count;
    public string? NextUndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;

    private sealed class SnapshotData
    {
        public List<TodoItem> Tasks { get; set; } = new();
        public List<Project> Projects { get; set; } = new();
    }

    private sealed record UndoEntry(string Label, string SnapshotJson);

    private static void NormalizeData(AppData data)
    {
        data.Tasks ??= new List<TodoItem>();
        data.Projects ??= new List<Project>();
        data.Settings ??= new AppSettings();
        data.Settings.QuickAddHotkey ??= new HotkeySetting();
        if (data.SchemaVersion <= 0) data.SchemaVersion = AppData.CurrentSchemaVersion;

        foreach (var task in data.Tasks)
        {
            task.Title ??= "";
            task.Notes ??= "";
            task.Subtasks ??= new List<Subtask>();
            task.ProjectId = string.IsNullOrWhiteSpace(task.ProjectId) ? null : task.ProjectId;
            foreach (var subtask in task.Subtasks)
            {
                subtask.Title ??= "";
                if (string.IsNullOrEmpty(subtask.Id)) subtask.Id = Ids.NewId();
            }
        }

        foreach (var project in data.Projects)
        {
            project.Name ??= "";
            project.Color = NormalizeColor(project.Color) ?? ProjectPalette[0];
            if (string.IsNullOrEmpty(project.Id)) project.Id = Ids.NewId();
        }
    }

    private static string? NormalizeColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color)) return null;
        var value = color.Trim();
        if (value.Length != 7 || value[0] != '#') return null;
        for (var i = 1; i < value.Length; i++)
        {
            if (!Uri.IsHexDigit(value[i])) return null;
        }
        return value.ToUpperInvariant();
    }

    private string CaptureSnapshot()
    {
        var snapshot = new SnapshotData { Tasks = Data.Tasks, Projects = Data.Projects };
        return JsonSerializer.Serialize(snapshot, JsonConfig.Options);
    }

    private bool AfterMutation(string beforeJson, string label)
    {
        if (CaptureSnapshot() == beforeJson) return false;
        _undo.Add(new UndoEntry(label, beforeJson));
        while (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        RaiseDataChanged();
        return true;
    }

    private T Mutate<T>(string label, Func<T> action)
    {
        var before = CaptureSnapshot();
        var result = action();
        AfterMutation(before, label);
        return result;
    }

    private void Mutate(string label, Action action)
    {
        var before = CaptureSnapshot();
        action();
        AfterMutation(before, label);
    }

    private void RaiseDataChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        SaveRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Applies a settings change without touching the undo stack.</summary>
    public bool UpdateSettings(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        var before = JsonSerializer.Serialize(Data.Settings, JsonConfig.Options);
        mutate(Data.Settings);
        Data.Settings.QuickAddHotkey ??= new HotkeySetting();
        var after = JsonSerializer.Serialize(Data.Settings, JsonConfig.Options);
        if (before == after) return false;

        SettingsChanged?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
        SaveRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        var snapshot = JsonSerializer.Deserialize<SnapshotData>(entry.SnapshotJson, JsonConfig.Options);
        if (snapshot is null) return false;

        Data.Tasks = snapshot.Tasks ?? new List<TodoItem>();
        Data.Projects = snapshot.Projects ?? new List<Project>();
        NormalizeData(Data);
        RaiseDataChanged();
        return true;
    }

    public TodoItem? FindTask(string id) => Data.Tasks.FirstOrDefault(t => t.Id == id);
    public Project? FindProject(string id) => Data.Projects.FirstOrDefault(p => p.Id == id);

    public string? GetProjectName(string? projectId)
    {
        if (projectId is null) return null;
        return Data.Projects.FirstOrDefault(p => p.Id == projectId)?.Name;
    }

    // ------------------------------------------------------------------ validation helpers

    private static (string Title, string Notes, List<Subtask> Subtasks) NormalizeDraft(TaskDraft draft)
    {
        var title = Truncate((draft.Title ?? "").Trim(), MaxTitleLength);
        var notes = Truncate((draft.Notes ?? "").Trim(), MaxNotesLength);
        var subtasks = new List<Subtask>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        if (draft.Subtasks is not null)
        {
            foreach (var source in draft.Subtasks)
            {
                if (source is null) continue;
                var subTitle = Truncate((source.Title ?? "").Trim(), MaxSubtaskLength);
                if (subTitle.Length == 0) continue;
                var id = string.IsNullOrWhiteSpace(source.Id) || !usedIds.Add(source.Id) ? Ids.NewId() : source.Id;
                usedIds.Add(id);
                subtasks.Add(new Subtask { Id = id, Title = subTitle, IsDone = source.IsDone });
            }
        }
        return (title, notes, subtasks);
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    private static int? NormalizeReminder(DateOnly? dueDate, int? minutesBefore)
    {
        if (dueDate is null || minutesBefore is null) return null;
        return Math.Clamp(minutesBefore.Value, 0, MaxReminderMinutes);
    }

    private Project? ResolveProject(TaskDraft draft, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(draft.ProjectName))
        {
            return GetOrCreateProjectCore(draft.ProjectName!, null, now);
        }

        if (!string.IsNullOrWhiteSpace(draft.ProjectId))
        {
            return Data.Projects.FirstOrDefault(p => p.Id == draft.ProjectId);
        }

        return null;
    }

    private Project GetOrCreateProjectCore(string name, string? color, DateTimeOffset now)
    {
        name = Truncate((name ?? "").Trim(), MaxProjectNameLength);
        if (name.Length == 0) throw new ArgumentException("项目名称不能为空。", nameof(name));

        var existing = Data.Projects.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;

        var normalizedColor = NormalizeColor(color);
        if (normalizedColor is null)
        {
            var used = new HashSet<string>(Data.Projects.Select(p => p.Color), StringComparer.OrdinalIgnoreCase);
            normalizedColor = ProjectPalette.FirstOrDefault(c => !used.Contains(c))
                ?? ProjectPalette[Data.Projects.Count % ProjectPalette.Length];
        }

        var project = new Project
        {
            Id = Ids.NewId(),
            Name = name,
            Color = normalizedColor,
            CreatedAt = now,
        };
        Data.Projects.Add(project);
        return project;
    }

    private static bool SubtaskListsEqual(IReadOnlyList<Subtask> a, IReadOnlyList<Subtask> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Id != b[i].Id || a[i].Title != b[i].Title || a[i].IsDone != b[i].IsDone) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ task mutations

    public TodoItem AddTask(TaskDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return Mutate("添加待办", () =>
        {
            var now = _clock();
            var normalized = NormalizeDraft(draft);
            if (normalized.Title.Length == 0) throw new ArgumentException("标题不能为空。", nameof(draft));

            var project = ResolveProject(draft, now);
            var reminder = NormalizeReminder(draft.DueDate, draft.ReminderMinutesBefore);
            var task = new TodoItem
            {
                Id = Ids.NewId(),
                Title = normalized.Title,
                Notes = normalized.Notes,
                Priority = draft.Priority,
                DueDate = draft.DueDate,
                DueTime = draft.DueDate is null ? null : draft.DueTime,
                ReminderMinutesBefore = reminder,
                ProjectId = project?.Id,
                IsStarred = draft.IsStarred,
                Subtasks = normalized.Subtasks,
                IsCompleted = false,
                CompletedAt = null,
                SortOrder = TaskRules.NextSortOrder(Data.Tasks),
                CreatedAt = now,
                UpdatedAt = now,
            };
            task.NextReminderAt = TaskRules.ScheduleNewReminder(task, now);
            Data.Tasks.Add(task);
            return task;
        });
    }

    public TodoItem AddQuickTask(QuickAddResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var draft = new TaskDraft
        {
            Title = result.Title,
            Priority = result.Priority,
            DueDate = result.DueDate,
            DueTime = result.DueTime,
            ProjectName = result.ProjectName,
            ReminderMinutesBefore = result.DueDate is null ? null : 0,
        };
        return AddTask(draft);
    }

    /// <summary>Applies an edit. Returns false when nothing changed. Preserves undo/redo metadata.</summary>
    public bool UpdateTask(string id, TaskDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return Mutate("编辑待办", () =>
        {
            var task = FindTask(id) ?? throw new KeyNotFoundException($"找不到待办：{id}");
            var now = _clock();
            var normalized = NormalizeDraft(draft);
            if (normalized.Title.Length == 0) throw new ArgumentException("标题不能为空。", nameof(draft));

            var project = ResolveProject(draft, now);
            var newProjectId = project?.Id;
            var newReminder = NormalizeReminder(draft.DueDate, draft.ReminderMinutesBefore);
            var newDueTime = draft.DueDate is null ? null : draft.DueTime;
            var newSubtasks = normalized.Subtasks;

            var same = task.Title == normalized.Title &&
                       task.Notes == normalized.Notes &&
                       task.Priority == draft.Priority &&
                       task.DueDate == draft.DueDate &&
                       task.DueTime == newDueTime &&
                       task.ReminderMinutesBefore == newReminder &&
                       task.ProjectId == newProjectId &&
                       task.IsStarred == draft.IsStarred &&
                       SubtaskListsEqual(task.Subtasks, newSubtasks);
            if (same) return false;

            var oldDue = task.DueDate;
            var oldTime = task.DueTime;
            var oldReminder = task.ReminderMinutesBefore;
            var wasCompleted = task.IsCompleted;
            var oldGroup = wasCompleted ? (TaskGroup?)null : TaskRules.Classify(task, now);
            var oldSortOrder = task.SortOrder;

            task.Title = normalized.Title;
            task.Notes = normalized.Notes;
            task.Priority = draft.Priority;
            task.DueDate = draft.DueDate;
            task.DueTime = newDueTime;
            task.ReminderMinutesBefore = newReminder;
            task.ProjectId = newProjectId;
            task.IsStarred = draft.IsStarred;
            task.Subtasks = newSubtasks;

            var reopenedBySubtasks = false;
            if (newSubtasks.Count > 0)
            {
                var allDone = newSubtasks.All(s => s.IsDone);
                if (allDone && !task.IsCompleted)
                {
                    task.IsCompleted = true;
                    task.CompletedAt = now;
                }
                else if (!allDone && task.IsCompleted)
                {
                    task.IsCompleted = false;
                    task.CompletedAt = null;
                    reopenedBySubtasks = true;
                }
            }

            if (task.IsCompleted)
            {
                task.NextReminderAt = null;
            }
            else
            {
                var scheduleChanged = oldDue != task.DueDate || oldTime != task.DueTime || oldReminder != task.ReminderMinutesBefore;
                if (scheduleChanged)
                {
                    task.NextReminderAt = TaskRules.ScheduleNewReminder(task, now);
                }
                else if (wasCompleted)
                {
                    // Reopened by an unchecked subtask: don't resurrect an old reminder automatically.
                    task.NextReminderAt = null;
                }
            }

            var groupChanged = oldGroup is not null && !task.IsCompleted && TaskRules.Classify(task, now) != oldGroup.Value;
            if (reopenedBySubtasks || groupChanged)
            {
                task.SortOrder = Math.Max(TaskRules.NextSortOrder(Data.Tasks), oldSortOrder + 10.0);
            }

            task.UpdatedAt = now;
            return true;
        });
    }

    /// <summary>
    /// Checks or unchecks a parent task. A parent with any open subtask cannot be completed
    /// directly (complete the subtasks first; the last one auto-completes the parent).
    /// Unchecking a completed parent reopens it and clears its subtasks.
    /// </summary>
    public bool SetCompleted(string id, bool completed)
    {
        return Mutate("切换完成状态", () =>
        {
            var task = FindTask(id) ?? throw new KeyNotFoundException($"找不到待办：{id}");
            if (task.IsCompleted == completed) return false;
            if (completed && task.Subtasks.Any(s => !s.IsDone)) return false;

            var now = _clock();
            task.IsCompleted = completed;
            task.CompletedAt = completed ? now : null;
            foreach (var subtask in task.Subtasks) subtask.IsDone = completed;
            task.NextReminderAt = null;
            if (!completed)
            {
                task.SortOrder = Math.Max(TaskRules.NextSortOrder(Data.Tasks), task.SortOrder + 10.0);
            }
            task.UpdatedAt = now;
            return true;
        });
    }

    /// <summary>Toggles one subtask and keeps the parent completion state consistent.</summary>
    public bool SetSubtaskDone(string taskId, string subtaskId, bool done)
    {
        return Mutate("更新子任务", () =>
        {
            var task = FindTask(taskId) ?? throw new KeyNotFoundException($"找不到待办：{taskId}");
            var subtask = task.Subtasks.FirstOrDefault(s => s.Id == subtaskId)
                ?? throw new KeyNotFoundException($"找不到子任务：{subtaskId}");
            if (subtask.IsDone == done) return false;

            var now = _clock();
            subtask.IsDone = done;
            task.UpdatedAt = now;

            if (task.Subtasks.Count > 0)
            {
                var allDone = task.Subtasks.All(s => s.IsDone);
                if (allDone && !task.IsCompleted)
                {
                    task.IsCompleted = true;
                    task.CompletedAt = now;
                    task.NextReminderAt = null;
                }
                else if (!allDone && task.IsCompleted)
                {
                    task.IsCompleted = false;
                    task.CompletedAt = null;
                    task.NextReminderAt = null;
                    task.SortOrder = Math.Max(TaskRules.NextSortOrder(Data.Tasks), task.SortOrder + 10.0);
                }
            }

            return true;
        });
    }

    public bool ToggleStar(string id)
    {
        return Mutate("切换标星", () =>
        {
            var task = FindTask(id) ?? throw new KeyNotFoundException($"找不到待办：{id}");
            var now = _clock();
            task.IsStarred = !task.IsStarred;
            task.UpdatedAt = now;
            return true;
        });
    }

    public bool DeleteTask(string id)
    {
        return Mutate("删除待办", () =>
        {
            var task = FindTask(id);
            if (task is null) return false;
            Data.Tasks.Remove(task);
            return true;
        });
    }

    /// <summary>Deletes completed tasks (all projects when projectId is null). Returns the count removed.</summary>
    public int ClearCompleted(string? projectId)
    {
        return Mutate("清空已完成", () =>
        {
            var removed = Data.Tasks.RemoveAll(t => t.IsCompleted && (projectId is null || t.ProjectId == projectId));
            return removed;
        });
    }

    // ------------------------------------------------------------------ ordering

    public void SetSortMode(SortMode mode)
    {
        if (Data.Settings.SortMode == mode) return;
        if (mode == SortMode.Manual)
        {
            var before = CaptureSnapshot();
            TaskRules.RenumberManual(Data.Tasks, _clock());
            Data.Settings.SortMode = mode;
            if (CaptureSnapshot() != before)
            {
                _undo.Add(new UndoEntry("切换为手动排序", before));
                while (_undo.Count > MaxUndo) _undo.RemoveAt(0);
            }
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            RaiseDataChanged();
        }
        else
        {
            UpdateSettings(s => s.SortMode = mode);
        }
    }

    /// <summary>Manual drag reorder within the same visible group.</summary>
    public bool MoveTask(string movedId, string targetId, bool insertAfter)
    {
        if (Data.Settings.SortMode != SortMode.Manual) return false;
        return Mutate("调整排序", () =>
        {
            var now = _clock();
            return TaskRules.MoveWithinGroup(Data.Tasks, movedId, targetId, insertAfter, now);
        });
    }

    // ------------------------------------------------------------------ reminders (non-undoable)

    /// <summary>Used by the reminder service when a reminder fires or is snoozed. Deliberately not undoable.</summary>
    public void SetNextReminder(string taskId, DateTimeOffset? next)
    {
        var task = FindTask(taskId);
        if (task is null || task.NextReminderAt == next) return;
        task.NextReminderAt = next;
        task.UpdatedAt = _clock();
        RaiseDataChanged();
    }

    // ------------------------------------------------------------------ projects

    public Project GetOrCreateProject(string name, string? color = null)
    {
        return Mutate("新建项目", () => GetOrCreateProjectCore(name, color, _clock()));
    }

    public bool RenameProject(string id, string newName)
    {
        return Mutate("重命名项目", () =>
        {
            var project = FindProject(id) ?? throw new KeyNotFoundException($"找不到项目：{id}");
            var name = Truncate((newName ?? "").Trim(), MaxProjectNameLength);
            if (name.Length == 0) throw new ArgumentException("项目名称不能为空。", nameof(newName));
            if (Data.Projects.Any(p => p.Id != id && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("已存在同名项目。");
            }
            if (project.Name == name) return false;
            project.Name = name;
            return true;
        });
    }

    public bool CycleProjectColor(string id)
    {
        return Mutate("更换项目颜色", () =>
        {
            var project = FindProject(id) ?? throw new KeyNotFoundException($"找不到项目：{id}");
            var index = Array.FindIndex(ProjectPalette, c => string.Equals(c, project.Color, StringComparison.OrdinalIgnoreCase));
            project.Color = ProjectPalette[(index + 1 + ProjectPalette.Length) % ProjectPalette.Length];
            return true;
        });
    }

    public bool DeleteProject(string id)
    {
        return Mutate("删除项目", () =>
        {
            var project = FindProject(id);
            if (project is null) return false;
            Data.Projects.Remove(project);
            var now = _clock();
            foreach (var task in Data.Tasks.Where(t => t.ProjectId == id))
            {
                task.ProjectId = null;
                task.UpdatedAt = now;
            }
            return true;
        });
    }
}
