using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using PaperEdge.App.Infrastructure;
using PaperEdge.Core;

namespace PaperEdge.App.ViewModels;

public sealed class ChoiceVm : ObservableObject
{
    private readonly Action<ChoiceVm>? _selectedByUser;
    private bool _isSelected;

    public ChoiceVm(string label, object? value, Brush? dotBrush = null, string? hint = null, Action<ChoiceVm>? selectedByUser = null)
    {
        Label = label;
        Value = value;
        DotBrush = dotBrush;
        Hint = hint;
        _selectedByUser = selectedByUser;
    }

    public string Label { get; }
    public object? Value { get; }
    public Brush? DotBrush { get; }
    public bool HasDot => DotBrush is not null;
    public string? Hint { get; }

    /// <summary>
    /// Bound TwoWay to the radio button's IsChecked. Any selection path (mouse, keyboard or
    /// UI Automation) reaches the owning view model through this setter.
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
            if (value) _selectedByUser?.Invoke(this);
        }
    }

    /// <summary>Applies a selection made by the owning view model without echoing back.</summary>
    public void SetSelectedSilently(bool value)
    {
        if (_isSelected == value) return;
        _isSelected = value;
        OnPropertyChanged();
    }
}

public sealed class CalendarDayVm
{
    public CalendarDayVm(DateOnly date, bool isCurrentMonth, bool isSelected, bool isToday)
    {
        Date = date;
        DayText = date.Day.ToString(CultureInfo.InvariantCulture);
        IsCurrentMonth = isCurrentMonth;
        IsSelected = isSelected;
        IsToday = isToday;
    }

    public DateOnly Date { get; }
    public string DayText { get; }
    public bool IsCurrentMonth { get; }
    public bool IsSelected { get; }
    public bool IsToday { get; }
}

public sealed class EditorSubtaskVm : ObservableObject
{
    private string _title;
    private bool _isDone;

    public EditorSubtaskVm(string id, string title, bool isDone)
    {
        Id = id;
        _title = title;
        _isDone = isDone;
    }

    public string Id { get; }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value ?? "");
    }

    public bool IsDone
    {
        get => _isDone;
        set => SetProperty(ref _isDone, value);
    }
}

/// <summary>
/// In-panel editor state. It never opens popups or system dropdowns: date picking uses an
/// inline calendar and all option pickers are chips, so the panel's auto-collapse logic
/// does not see a foreign window stealing activation.
/// </summary>
public sealed class TaskEditorVm : ObservableObject
{
    private readonly TodoStore _store;
    private readonly Func<DateTimeOffset> _clock;

    private string _title;
    private string _notes;
    private string _errorMessage = "";
    private Priority _priority;
    private DateOnly? _dueDate;
    private bool _hasTime;
    private string _timeText;
    private int? _reminderMinutesBefore;
    private string? _selectedProjectId;
    private string _newProjectName = "";
    private string _newSubtaskTitle = "";
    private bool _isStarred;
    private bool _isCalendarOpen;
    private DateOnly _calendarMonth;
    private string _dueDisplayText = "";
    private string _reminderPreview = "";
    private bool _suppressProjectReset;

    public TaskEditorVm(TodoItem task, TodoStore store, Func<DateTimeOffset> clock)
    {
        _store = store;
        _clock = clock;
        TaskId = task.Id;
        StartedCompleted = task.IsCompleted;

        _title = task.Title;
        _notes = task.Notes;
        _priority = task.Priority;
        _dueDate = task.DueDate;
        _hasTime = task.DueDate is not null && task.DueTime is not null;
        _timeText = task.DueTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
        TimeOptions = TimeOptionList.Build(_timeText);
        _reminderMinutesBefore = task.DueDate is not null ? task.ReminderMinutesBefore : null;
        _selectedProjectId = task.ProjectId;
        _isStarred = task.IsStarred;

        foreach (var subtask in task.Subtasks)
        {
            Subtasks.Add(new EditorSubtaskVm(subtask.Id, subtask.Title, subtask.IsDone));
        }

        PriorityChoices.Add(new ChoiceVm("无", Priority.None, selectedByUser: OnPriorityChoiceSelected));
        PriorityChoices.Add(new ChoiceVm("P0", Priority.P0, selectedByUser: OnPriorityChoiceSelected));
        PriorityChoices.Add(new ChoiceVm("P1", Priority.P1, selectedByUser: OnPriorityChoiceSelected));
        PriorityChoices.Add(new ChoiceVm("P2", Priority.P2, selectedByUser: OnPriorityChoiceSelected));
        PriorityChoices.Add(new ChoiceVm("P3", Priority.P3, selectedByUser: OnPriorityChoiceSelected));
        SelectPriorityCore(_priority);

        foreach (var preset in TaskRules.ReminderPresets)
        {
            ReminderChoices.Add(new ChoiceVm(preset.Label, preset.MinutesBefore, selectedByUser: OnReminderChoiceSelected));
        }
        SelectReminderCore(_reminderMinutesBefore);

        ProjectChoices.Add(new ChoiceVm("无项目", null, selectedByUser: OnProjectChoiceSelected));
        foreach (var project in _store.Projects)
        {
            ProjectChoices.Add(new ChoiceVm(project.Name, project.Id, UiBrushes.FromHex(project.Color), selectedByUser: OnProjectChoiceSelected));
        }
        SelectProjectCore(_selectedProjectId);

        SelectPriorityCommand = new RelayCommand(parameter =>
        {
            if (parameter is ChoiceVm choice && choice.Value is Priority priority) SelectPriorityCore(priority);
        });
        SelectReminderCommand = new RelayCommand(parameter =>
        {
            if (parameter is not ChoiceVm choice) return;
            int? minutes = choice.Value is int value ? value : null;
            SelectReminderCore(minutes);
        });
        SelectProjectCommand = new RelayCommand(parameter =>
        {
            if (parameter is ChoiceVm choice) OnProjectChoiceSelected(choice);
        });
        ToggleCalendarCommand = new RelayCommand(ToggleCalendar);
        PrevMonthCommand = new RelayCommand(() => ChangeMonth(-1));
        NextMonthCommand = new RelayCommand(() => ChangeMonth(1));
        PickCalendarDayCommand = new RelayCommand(parameter =>
        {
            if (parameter is not CalendarDayVm day) return;
            ApplyDate(day.Date);
            IsCalendarOpen = false;
        });
        SetDateQuickCommand = new RelayCommand(parameter =>
        {
            if (parameter is string which) ApplyQuickDate(which);
        });
        AddSubtaskCommand = new RelayCommand(AddSubtask);
        RemoveSubtaskCommand = new RelayCommand(parameter =>
        {
            if (parameter is EditorSubtaskVm vm) Subtasks.Remove(vm);
        });

        _calendarMonth = FirstOfMonth(_dueDate ?? TaskRules.Today(_clock()));
        BuildCalendar();
        UpdateDueDisplayText();
        UpdateReminderPreview();
    }

    public string TaskId { get; }
    public bool StartedCompleted { get; }

    public ObservableCollection<ChoiceVm> PriorityChoices { get; } = new();
    public ObservableCollection<ChoiceVm> ReminderChoices { get; } = new();
    public ObservableCollection<ChoiceVm> ProjectChoices { get; } = new();
    public ObservableCollection<EditorSubtaskVm> Subtasks { get; } = new();
    public ObservableCollection<CalendarDayVm> CalendarDays { get; } = new();

    public RelayCommand SelectPriorityCommand { get; }
    public RelayCommand SelectReminderCommand { get; }
    public RelayCommand SelectProjectCommand { get; }
    public RelayCommand ToggleCalendarCommand { get; }
    public RelayCommand PrevMonthCommand { get; }
    public RelayCommand NextMonthCommand { get; }
    public RelayCommand PickCalendarDayCommand { get; }
    public RelayCommand SetDateQuickCommand { get; }
    public RelayCommand AddSubtaskCommand { get; }
    public RelayCommand RemoveSubtaskCommand { get; }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value ?? "");
    }

    public string Notes
    {
        get => _notes;
        set => SetProperty(ref _notes, value ?? "");
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => _errorMessage.Length > 0;

    public void SetError(string message) => ErrorMessage = message;

    public bool IsStarred
    {
        get => _isStarred;
        set => SetProperty(ref _isStarred, value);
    }

    public bool HasDue => _dueDate is not null;

    public string DueDisplayText
    {
        get => _dueDisplayText;
        private set => SetProperty(ref _dueDisplayText, value);
    }

    public bool HasTime
    {
        get => _hasTime;
        set
        {
            if (_dueDate is null) value = false;
            if (!SetProperty(ref _hasTime, value)) return;
            if (value && string.IsNullOrWhiteSpace(_timeText))
            {
                _timeText = "09:00";
                OnPropertyChanged(nameof(TimeText));
            }
            UpdateDueDisplayText();
            UpdateReminderPreview();
        }
    }

    public string TimeText
    {
        get => _timeText;
        set
        {
            if (!SetProperty(ref _timeText, value ?? "")) return;
            UpdateDueDisplayText();
            UpdateReminderPreview();
        }
    }

    public IReadOnlyList<string> TimeOptions { get; }

    public string NewProjectName
    {
        get => _newProjectName;
        set
        {
            var text = value ?? "";
            if (!SetProperty(ref _newProjectName, text)) return;
            if (_suppressProjectReset || string.IsNullOrWhiteSpace(text)) return;

            // Typing a new project name overrides the selected project chip.
            _selectedProjectId = null;
            foreach (var choice in ProjectChoices) choice.SetSelectedSilently(false);
        }
    }

    public string NewSubtaskTitle
    {
        get => _newSubtaskTitle;
        set => SetProperty(ref _newSubtaskTitle, value ?? "");
    }

    public bool IsCalendarOpen
    {
        get => _isCalendarOpen;
        set => SetProperty(ref _isCalendarOpen, value);
    }

    public string CalendarMonthText => $"{_calendarMonth.Year}年{_calendarMonth.Month}月";

    public string ReminderPreview
    {
        get => _reminderPreview;
        private set => SetProperty(ref _reminderPreview, value);
    }

    // ------------------------------------------------------------------ selection helpers

    private void OnPriorityChoiceSelected(ChoiceVm choice)
    {
        if (choice.Value is Priority priority) SelectPriorityCore(priority);
    }

    private void OnReminderChoiceSelected(ChoiceVm choice)
    {
        int? minutes = choice.Value is int value ? value : null;
        SelectReminderCore(minutes);
    }

    private void OnProjectChoiceSelected(ChoiceVm choice)
    {
        SelectProjectCore(choice.Value as string);
        if (_newProjectName.Length > 0)
        {
            _suppressProjectReset = true;
            NewProjectName = "";
            _suppressProjectReset = false;
        }
    }

    private void SelectPriorityCore(Priority priority)
    {
        _priority = priority;
        foreach (var choice in PriorityChoices)
        {
            choice.SetSelectedSilently(choice.Value is Priority p && p == priority);
        }
    }

    private void SelectReminderCore(int? minutesBefore)
    {
        _reminderMinutesBefore = minutesBefore;
        foreach (var choice in ReminderChoices)
        {
            var value = choice.Value is int valueInt ? valueInt : (int?)null;
            choice.SetSelectedSilently(value == minutesBefore);
        }
        UpdateReminderPreview();
    }

    private void SelectProjectCore(string? projectId)
    {
        _selectedProjectId = string.IsNullOrWhiteSpace(projectId) ? null : projectId;
        foreach (var choice in ProjectChoices)
        {
            choice.SetSelectedSilently(string.Equals(choice.Value as string, _selectedProjectId, StringComparison.Ordinal));
        }
    }

    // ------------------------------------------------------------------ dates and calendar

    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    private void ApplyDate(DateOnly? date)
    {
        var hadDue = _dueDate is not null;
        _dueDate = date;

        if (date is null)
        {
            if (_hasTime)
            {
                _hasTime = false;
                OnPropertyChanged(nameof(HasTime));
            }
            if (_timeText.Length > 0)
            {
                _timeText = "";
                OnPropertyChanged(nameof(TimeText));
            }
            if (_reminderMinutesBefore is not null)
            {
                SelectReminderCore(null);
            }
        }
        else if (!hadDue && _reminderMinutesBefore is null)
        {
            // Setting a deadline on a task without a reminder defaults to "at due time".
            SelectReminderCore(0);
        }

        _calendarMonth = FirstOfMonth(date ?? TaskRules.Today(_clock()));
        OnPropertyChanged(nameof(HasDue));
        BuildCalendar();
        UpdateDueDisplayText();
        UpdateReminderPreview();
    }

    private void ApplyQuickDate(string which)
    {
        var today = TaskRules.Today(_clock());
        switch (which)
        {
            case "clear":
                ApplyDate(null);
                break;
            case "today":
                ApplyDate(today);
                break;
            case "tomorrow":
                ApplyDate(today.AddDays(1));
                break;
            case "nextMonday":
            {
                var offset = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
                if (offset == 0) offset = 7;
                ApplyDate(today.AddDays(offset));
                break;
            }
        }
    }

    private void ToggleCalendar()
    {
        if (!IsCalendarOpen)
        {
            _calendarMonth = FirstOfMonth(_dueDate ?? TaskRules.Today(_clock()));
            BuildCalendar();
        }
        IsCalendarOpen = !IsCalendarOpen;
    }

    private void ChangeMonth(int delta)
    {
        _calendarMonth = _calendarMonth.AddMonths(delta);
        BuildCalendar();
    }

    private void BuildCalendar()
    {
        CalendarDays.Clear();
        var first = new DateOnly(_calendarMonth.Year, _calendarMonth.Month, 1);
        var offset = ((int)first.DayOfWeek + 6) % 7; // Monday-based grid
        var start = first.AddDays(-offset);
        var today = TaskRules.Today(_clock());

        for (var i = 0; i < 42; i++)
        {
            var date = start.AddDays(i);
            CalendarDays.Add(new CalendarDayVm(
                date,
                isCurrentMonth: date.Year == first.Year && date.Month == first.Month,
                isSelected: _dueDate == date,
                isToday: date == today));
        }
        OnPropertyChanged(nameof(CalendarMonthText));
    }

    private void UpdateDueDisplayText()
    {
        if (_dueDate is not { } date)
        {
            DueDisplayText = "未设置";
            return;
        }

        var today = TaskRules.Today(_clock());
        var day = date == today ? "今天" : date == today.AddDays(1) ? "明天" : $"{date.Month}月{date.Day}日 {TaskRules.WeekdayName(date.DayOfWeek)}";
        var text = day;
        if (_hasTime && TryParseTime(_timeText, out var time))
        {
            text += " " + time.ToString("HH\\:mm", CultureInfo.InvariantCulture);
        }
        DueDisplayText = text;
    }

    private static bool TryParseTime(string? text, out TimeOnly time) => TimeTextParser.TryParse(text, out time);

    private void UpdateReminderPreview()
    {
        var now = _clock();
        if (_dueDate is null)
        {
            ReminderPreview = "设置截止日期后才会提醒；只填日期时按当天 09:00 计算。";
            return;
        }
        if (_reminderMinutesBefore is null)
        {
            ReminderPreview = "到点不会通知。";
            return;
        }

        TimeOnly? time = null;
        if (_hasTime)
        {
            if (!TryParseTime(_timeText, out var parsed))
            {
                ReminderPreview = "时间格式应为 HH:mm，例如 09:30。";
                return;
            }
            time = parsed;
        }

        var probe = new TodoItem { DueDate = _dueDate, DueTime = time, ReminderMinutesBefore = _reminderMinutesBefore };
        var at = TaskRules.ComputeReminderMoment(probe, now);
        if (at is null)
        {
            ReminderPreview = "到点不会通知。";
            return;
        }
        if (at.Value <= now)
        {
            ReminderPreview = "提醒时刻已过，保存后不会立即提醒。";
            return;
        }

        var local = at.Value.DateTime;
        var today = DateOnly.FromDateTime(now.DateTime);
        var date = DateOnly.FromDateTime(local);
        var day = date == today ? "今天" : date == today.AddDays(1) ? "明天" : $"{date.Month}月{date.Day}日";
        ReminderPreview = $"将于 {day} {local.ToString("HH\\:mm", CultureInfo.InvariantCulture)} 提醒。";
    }

    // ------------------------------------------------------------------ subtasks and save

    private void AddSubtask()
    {
        var title = NewSubtaskTitle.Trim();
        if (title.Length == 0) return;
        if (title.Length > TodoStore.MaxSubtaskLength) title = title[..TodoStore.MaxSubtaskLength];
        Subtasks.Add(new EditorSubtaskVm(Ids.NewId(), title, isDone: false));
        NewSubtaskTitle = "";
    }

    public bool TryBuildDraft(out TaskDraft draft, out string error)
    {
        draft = new TaskDraft();
        error = "";
        ErrorMessage = "";

        var title = Title.Trim();
        if (title.Length == 0)
        {
            error = "请填写待办标题。";
            ErrorMessage = error;
            return false;
        }
        if (title.Length > TodoStore.MaxTitleLength)
        {
            error = $"标题不能超过 {TodoStore.MaxTitleLength} 个字符。";
            ErrorMessage = error;
            return false;
        }

        TimeOnly? dueTime = null;
        if (_dueDate is not null && _hasTime)
        {
            if (!TryParseTime(_timeText, out var parsed))
            {
                error = "时间格式应为 HH:mm，例如 09:30。";
                ErrorMessage = error;
                return false;
            }
            dueTime = parsed;
        }

        var newProject = NewProjectName.Trim();
        draft = new TaskDraft
        {
            Title = title,
            Notes = Notes.Trim(),
            Priority = _priority,
            DueDate = _dueDate,
            DueTime = dueTime,
            ReminderMinutesBefore = _dueDate is null ? null : _reminderMinutesBefore,
            ProjectId = newProject.Length > 0 ? null : _selectedProjectId,
            ProjectName = newProject.Length > 0 ? newProject : null,
            IsStarred = _isStarred,
            Subtasks = Subtasks
                .Select(s => new Subtask { Id = s.Id, Title = s.Title.Trim(), IsDone = s.IsDone })
                .ToList(),
        };
        return true;
    }
}

/// <summary>Shared parser for the optional HH:mm time fields (task editor and quick-add picker).</summary>
internal static class TimeTextParser
{
    private static readonly string[] Formats = { "H:mm", "HH:mm" };

    public static bool TryParse(string? text, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim().Replace('：', ':');
        return TimeOnly.TryParseExact(normalized, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }
}
