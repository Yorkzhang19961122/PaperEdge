using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using PaperEdge.App.Infrastructure;
using PaperEdge.Core;

namespace PaperEdge.App.ViewModels;

public enum QuickAddPickerMode
{
    None = 0,
    Project = 1,
    Priority = 2,
    Due = 3,
}

/// <summary>
/// Quick-add composer: project, priority and due/reminder pickers displayed at the right edge of
/// the quick-add input bar. Picker values are optional and override inline tokens in the typed
/// text for the same field; everything can also still be typed with #project !p1 @tomorrow.
/// </summary>
public sealed partial class PanelViewModel
{
    private QuickAddPickerMode _quickAddPicker = QuickAddPickerMode.None;
    private string? _quickAddProjectId;
    private Priority _quickAddPriority = Priority.None;
    private DateOnly? _quickAddDueDate;
    private bool _quickAddHasTime;
    private string _quickAddTimeText = "";
    private int? _quickAddReminderMinutes;
    private string _quickAddNewProjectName = "";
    private string _quickAddError = "";
    private DateOnly _quickAddCalendarMonth;

    public ObservableCollection<ChoiceVm> QuickAddProjectChoices { get; } = new();
    public ObservableCollection<ChoiceVm> QuickAddPriorityChoices { get; } = new();
    public ObservableCollection<ChoiceVm> QuickAddReminderChoices { get; } = new();
    public ObservableCollection<CalendarDayVm> QuickAddCalendarDays { get; } = new();
    public IReadOnlyList<string> QuickAddTimeOptions => TimeOptionList.Default;

    // ------------------------------------------------------------------ picker state

    public QuickAddPickerMode QuickAddPicker
    {
        get => _quickAddPicker;
        private set
        {
            if (!SetProperty(ref _quickAddPicker, value)) return;
            OnPropertyChanged(nameof(IsQuickAddPickerOpen));
            OnPropertyChanged(nameof(ShowQuickAddProjectPicker));
            OnPropertyChanged(nameof(ShowQuickAddPriorityPicker));
            OnPropertyChanged(nameof(ShowQuickAddDuePicker));
            OnPropertyChanged(nameof(QuickAddPickerTitle));
        }
    }

    public bool IsQuickAddPickerOpen => _quickAddPicker != QuickAddPickerMode.None;
    public bool ShowQuickAddProjectPicker => _quickAddPicker == QuickAddPickerMode.Project;
    public bool ShowQuickAddPriorityPicker => _quickAddPicker == QuickAddPickerMode.Priority;
    public bool ShowQuickAddDuePicker => _quickAddPicker == QuickAddPickerMode.Due;

    public string QuickAddPickerTitle => _quickAddPicker switch
    {
        QuickAddPickerMode.Project => "选择项目",
        QuickAddPickerMode.Priority => "选择优先级",
        QuickAddPickerMode.Due => "截止时间与提醒",
        _ => "",
    };

    // ------------------------------------------------------------------ summary values shown on the quick-add bar

    public bool HasQuickAddProject => _quickAddProjectId is not null && _store.FindProject(_quickAddProjectId) is not null;
    public string QuickAddProjectLabel => _store.GetProjectName(_quickAddProjectId) ?? "项目";

    public Brush? QuickAddProjectBrush
    {
        get
        {
            var project = _quickAddProjectId is null ? null : _store.FindProject(_quickAddProjectId);
            return project is null ? null : UiBrushes.FromHex(project.Color);
        }
    }

    public bool HasQuickAddPriority => _quickAddPriority != Priority.None;
    public string QuickAddPriorityKey => _quickAddPriority.ToString();
    public string QuickAddPriorityButtonText => _quickAddPriority == Priority.None ? "优先级" : TaskRules.PriorityLabel(_quickAddPriority);
    public bool QuickAddHasDue => _quickAddDueDate is not null;

    public string QuickAddDueButtonText
    {
        get
        {
            if (_quickAddDueDate is null) return "截止";
            var probe = new TodoItem
            {
                DueDate = _quickAddDueDate,
                DueTime = _quickAddHasTime && TimeTextParser.TryParse(_quickAddTimeText, out var time) ? time : null,
            };
            return TaskRules.FormatDue(probe, _clock());
        }
    }

    public string QuickAddDueDisplayText
    {
        get
        {
            if (_quickAddDueDate is null) return "未设置";
            var date = _quickAddDueDate.Value;
            var weekdays = "日一二三四五六";
            var prefix = date.Year == _clock().Year ? "" : date.Year + "年";
            var text = $"{prefix}{date.Month}月{date.Day}日 周{weekdays[(int)date.DayOfWeek]}";
            if (_quickAddHasTime && TimeTextParser.TryParse(_quickAddTimeText, out var time))
            {
                text += " " + time.ToString("HH\\:mm", CultureInfo.InvariantCulture);
            }
            return text;
        }
    }

    public string QuickAddReminderPreview => BuildQuickAddReminderPreview();
    public string QuickAddCalendarMonthText => $"{_quickAddCalendarMonth.Year}年{_quickAddCalendarMonth.Month}月";

    public bool QuickAddHasTime
    {
        get => _quickAddHasTime;
        set
        {
            if (_quickAddDueDate is null) value = false;
            if (!SetProperty(ref _quickAddHasTime, value)) return;
            if (value && string.IsNullOrWhiteSpace(_quickAddTimeText))
            {
                _quickAddTimeText = "09:00";
                OnPropertyChanged(nameof(QuickAddTimeText));
            }
            ClearQuickAddError();
            RaiseQuickAddSummaryProperties();
        }
    }

    public string QuickAddTimeText
    {
        get => _quickAddTimeText;
        set
        {
            if (!SetProperty(ref _quickAddTimeText, value ?? "")) return;
            ClearQuickAddError();
            RaiseQuickAddSummaryProperties();
        }
    }

    public string QuickAddNewProjectName
    {
        get => _quickAddNewProjectName;
        set
        {
            if (!SetProperty(ref _quickAddNewProjectName, value ?? "")) return;
            ClearQuickAddError();
        }
    }

    public string QuickAddError
    {
        get => _quickAddError;
        private set
        {
            if (SetProperty(ref _quickAddError, value ?? "")) OnPropertyChanged(nameof(HasQuickAddError));
        }
    }

    public bool HasQuickAddError => _quickAddError.Length > 0;

    // ------------------------------------------------------------------ picker open/close and selections

    public void ToggleQuickAddPicker(QuickAddPickerMode mode)
    {
        if (mode == QuickAddPickerMode.None || _quickAddPicker == mode)
        {
            CloseQuickAddPicker();
            return;
        }

        if (mode == QuickAddPickerMode.Due)
        {
            _quickAddCalendarMonth = FirstOfMonth(_quickAddDueDate ?? TaskRules.Today(_clock()));
            BuildQuickAddCalendar();
        }
        QuickAddPicker = mode;
        ClearQuickAddError();
    }

    public void CloseQuickAddPicker(bool focusInput = true)
    {
        if (_quickAddPicker != QuickAddPickerMode.None) QuickAddPicker = QuickAddPickerMode.None;
        if (_quickAddError.Length > 0) ClearQuickAddError();
        if (focusInput) QuickAddFocusRequested?.Invoke();
    }

    private void OpenQuickAddPickerForError(QuickAddPickerMode mode, string message)
    {
        if (mode == QuickAddPickerMode.Due)
        {
            _quickAddCalendarMonth = FirstOfMonth(_quickAddDueDate ?? TaskRules.Today(_clock()));
            BuildQuickAddCalendar();
        }
        QuickAddPicker = mode;
        QuickAddError = message;
    }

    private void OnQuickAddProjectChoiceSelected(ChoiceVm choice)
    {
        _quickAddProjectId = choice.Value as string;
        RaiseQuickAddSummaryProperties();
        CloseQuickAddPicker();
    }

    private void OnQuickAddPriorityChoiceSelected(ChoiceVm choice)
    {
        if (choice.Value is not Priority priority) return;
        _quickAddPriority = priority;
        RaiseQuickAddSummaryProperties();
        CloseQuickAddPicker();
    }

    private void OnQuickAddReminderChoiceSelected(ChoiceVm choice)
    {
        _quickAddReminderMinutes = choice.Value is int value ? value : null;
        foreach (var reminderChoice in QuickAddReminderChoices)
        {
            reminderChoice.SetSelectedSilently(ReferenceEquals(reminderChoice, choice));
        }
        ClearQuickAddError();
        OnPropertyChanged(nameof(QuickAddReminderPreview));
    }

    public bool CreateQuickAddProject()
    {
        var name = QuickAddNewProjectName.Trim();
        if (name.Length == 0)
        {
            QuickAddError = "请输入项目名称。";
            return false;
        }
        if (name.Length > TodoStore.MaxProjectNameLength)
        {
            QuickAddError = $"项目名称不能超过 {TodoStore.MaxProjectNameLength} 个字符。";
            return false;
        }

        Project project;
        try
        {
            project = _store.GetOrCreateProject(name);
        }
        catch (ArgumentException ex)
        {
            QuickAddError = ex.Message;
            return false;
        }

        _quickAddProjectId = project.Id;
        _quickAddNewProjectName = "";
        OnPropertyChanged(nameof(QuickAddNewProjectName));
        CloseQuickAddPicker();
        RaiseQuickAddSummaryProperties();
        return true;
    }

    // ------------------------------------------------------------------ due date, time and reminder picker

    public void PickQuickAddDate(DateOnly date) => SetQuickAddDate(date);

    public void SetQuickAddDateQuick(string which)
    {
        var today = TaskRules.Today(_clock());
        switch (which)
        {
            case "today":
                SetQuickAddDate(today);
                break;
            case "tomorrow":
                SetQuickAddDate(today.AddDays(1));
                break;
            case "nextMonday":
            {
                var offset = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
                if (offset == 0) offset = 7;
                SetQuickAddDate(today.AddDays(offset));
                break;
            }
            case "clear":
                SetQuickAddDate(null);
                break;
        }
    }

    public void QuickAddPreviousMonth()
    {
        _quickAddCalendarMonth = _quickAddCalendarMonth.AddMonths(-1);
        BuildQuickAddCalendar();
    }

    public void QuickAddNextMonth()
    {
        _quickAddCalendarMonth = _quickAddCalendarMonth.AddMonths(1);
        BuildQuickAddCalendar();
    }

    private void SetQuickAddDate(DateOnly? date)
    {
        var hadDue = _quickAddDueDate is not null;
        _quickAddDueDate = date;

        if (date is not null)
        {
            _quickAddCalendarMonth = FirstOfMonth(date.Value);
            if (!hadDue && _quickAddReminderMinutes is null) SetQuickAddReminderSilently(0);
        }
        else
        {
            if (_quickAddHasTime)
            {
                _quickAddHasTime = false;
                OnPropertyChanged(nameof(QuickAddHasTime));
            }
            if (_quickAddTimeText.Length > 0)
            {
                _quickAddTimeText = "";
                OnPropertyChanged(nameof(QuickAddTimeText));
            }
            if (_quickAddReminderMinutes is not null) SetQuickAddReminderSilently(null);
        }

        ClearQuickAddError();
        BuildQuickAddCalendar();
        RaiseQuickAddSummaryProperties();
    }

    private void SetQuickAddReminderSilently(int? minutesBefore)
    {
        _quickAddReminderMinutes = minutesBefore;
        foreach (var choice in QuickAddReminderChoices)
        {
            var value = choice.Value is int valueInt ? valueInt : (int?)null;
            choice.SetSelectedSilently(value == minutesBefore);
        }
    }

    private void BuildQuickAddCalendar()
    {
        QuickAddCalendarDays.Clear();
        var first = FirstOfMonth(_quickAddCalendarMonth);
        var offset = ((int)first.DayOfWeek + 6) % 7;
        var start = first.AddDays(-offset);
        var today = TaskRules.Today(_clock());
        for (var i = 0; i < 42; i++)
        {
            var date = start.AddDays(i);
            QuickAddCalendarDays.Add(new CalendarDayVm(
                date,
                isCurrentMonth: date.Year == first.Year && date.Month == first.Month,
                isSelected: _quickAddDueDate == date,
                isToday: date == today));
        }
        OnPropertyChanged(nameof(QuickAddCalendarMonthText));
    }

    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    private string BuildQuickAddReminderPreview()
    {
        var now = _clock();
        if (_quickAddDueDate is null)
        {
            return "先选择截止日期；只填日期时按当天 09:00 计算提醒，可在上方选择提醒方式。";
        }
        if (_quickAddReminderMinutes is null) return "到期不会提醒。";

        TimeOnly? time = null;
        if (_quickAddHasTime)
        {
            if (!TimeTextParser.TryParse(_quickAddTimeText, out var parsed)) return "时间格式应为 HH:mm，例如 09:30。";
            time = parsed;
        }

        var probe = new TodoItem { DueDate = _quickAddDueDate, DueTime = time, ReminderMinutesBefore = _quickAddReminderMinutes };
        var at = TaskRules.ComputeReminderMoment(probe, now);
        if (at is null) return "到期不会提醒。";
        if (at.Value <= now) return "提醒时刻已过，创建后不会立即提醒。";

        var local = at.Value.DateTime;
        var today = DateOnly.FromDateTime(now.DateTime);
        var date = DateOnly.FromDateTime(local);
        var day = date == today ? "今天" : date == today.AddDays(1) ? "明天" : $"{date.Month}月{date.Day}日";
        return $"将于 {day} {local.ToString("HH\\:mm", CultureInfo.InvariantCulture)} 提醒。";
    }

    // ------------------------------------------------------------------ rebuild and submit

    /// <summary>Rebuilds the picker choices after the panel refreshes (projects may have changed).</summary>
    private void RefreshQuickAddComposer()
    {
        if (_quickAddProjectId is not null && _store.FindProject(_quickAddProjectId) is null)
        {
            _quickAddProjectId = null;
        }

        QuickAddProjectChoices.Clear();
        var noneChoice = new ChoiceVm("无项目", null, selectedByUser: OnQuickAddProjectChoiceSelected);
        noneChoice.SetSelectedSilently(_quickAddProjectId is null);
        QuickAddProjectChoices.Add(noneChoice);
        foreach (var project in _store.Projects)
        {
            var choice = new ChoiceVm(project.Name, project.Id, UiBrushes.FromHex(project.Color), selectedByUser: OnQuickAddProjectChoiceSelected);
            choice.SetSelectedSilently(string.Equals(project.Id, _quickAddProjectId, StringComparison.Ordinal));
            QuickAddProjectChoices.Add(choice);
        }

        QuickAddPriorityChoices.Clear();
        foreach (var (label, value) in QuickAddPriorityOptions)
        {
            var choice = new ChoiceVm(label, value, selectedByUser: OnQuickAddPriorityChoiceSelected);
            choice.SetSelectedSilently(value == _quickAddPriority);
            QuickAddPriorityChoices.Add(choice);
        }

        QuickAddReminderChoices.Clear();
        foreach (var preset in TaskRules.ReminderPresets)
        {
            var choice = new ChoiceVm(preset.Label, preset.MinutesBefore, selectedByUser: OnQuickAddReminderChoiceSelected);
            var value = preset.MinutesBefore;
            choice.SetSelectedSilently(value == _quickAddReminderMinutes);
            QuickAddReminderChoices.Add(choice);
        }

        BuildQuickAddCalendar();
        RaiseQuickAddSummaryProperties();
    }

    private static readonly (string Label, Priority Value)[] QuickAddPriorityOptions =
    {
        ("无", Priority.None),
        ("P0", Priority.P0),
        ("P1", Priority.P1),
        ("P2", Priority.P2),
        ("P3", Priority.P3),
    };

    private void RaiseQuickAddSummaryProperties()
    {
        OnPropertyChanged(nameof(HasQuickAddProject));
        OnPropertyChanged(nameof(QuickAddProjectLabel));
        OnPropertyChanged(nameof(QuickAddProjectBrush));
        OnPropertyChanged(nameof(HasQuickAddPriority));
        OnPropertyChanged(nameof(QuickAddPriorityKey));
        OnPropertyChanged(nameof(QuickAddPriorityButtonText));
        OnPropertyChanged(nameof(QuickAddHasDue));
        OnPropertyChanged(nameof(QuickAddDueButtonText));
        OnPropertyChanged(nameof(QuickAddDueDisplayText));
        OnPropertyChanged(nameof(QuickAddReminderPreview));
        OnPropertyChanged(nameof(QuickAddCalendarMonthText));
    }

    private void ClearQuickAddError()
    {
        if (_quickAddError.Length > 0) QuickAddError = "";
    }

    private bool AddQuickTaskWithComposer(string input)
    {
        var now = _clock();
        var parsed = QuickAddParser.Parse(input, now);
        if (!parsed.HasTitle) return false;

        DateOnly? dueDate;
        TimeOnly? dueTime;
        int? reminder;
        if (_quickAddDueDate is not null)
        {
            dueDate = _quickAddDueDate;
            dueTime = null;
            if (_quickAddHasTime)
            {
                if (!TimeTextParser.TryParse(_quickAddTimeText, out var parsedTime))
                {
                    OpenQuickAddPickerForError(QuickAddPickerMode.Due, "时间格式应为 HH:mm，例如 09:30。");
                    return false;
                }
                dueTime = parsedTime;
            }
            reminder = _quickAddReminderMinutes;
        }
        else
        {
            dueDate = parsed.DueDate;
            dueTime = parsed.DueTime;
            reminder = dueDate is null ? null : 0;
        }
        if (dueDate is null)
        {
            dueTime = null;
            reminder = null;
        }

        var priority = HasQuickAddPriority ? _quickAddPriority : parsed.Priority;
        var projectId = HasQuickAddProject ? _quickAddProjectId : null;
        var projectName = projectId is null ? parsed.ProjectName : null;

        var draft = new TaskDraft
        {
            Title = parsed.Title,
            Priority = priority,
            DueDate = dueDate,
            DueTime = dueTime,
            ReminderMinutesBefore = reminder,
            ProjectId = projectId,
            ProjectName = projectName,
        };

        try
        {
            _store.AddTask(draft);
        }
        catch (ArgumentException)
        {
            return false;
        }

        ResetQuickAddComposer();
        return true;
    }

    private void ResetQuickAddComposer()
    {
        _quickAddProjectId = null;
        _quickAddPriority = Priority.None;
        _quickAddDueDate = null;
        if (_quickAddHasTime)
        {
            _quickAddHasTime = false;
            OnPropertyChanged(nameof(QuickAddHasTime));
        }
        if (_quickAddTimeText.Length > 0)
        {
            _quickAddTimeText = "";
            OnPropertyChanged(nameof(QuickAddTimeText));
        }
        _quickAddReminderMinutes = null;
        if (_quickAddNewProjectName.Length > 0)
        {
            _quickAddNewProjectName = "";
            OnPropertyChanged(nameof(QuickAddNewProjectName));
        }
        _quickAddCalendarMonth = FirstOfMonth(TaskRules.Today(_clock()));
        CloseQuickAddPicker(focusInput: false);
        RefreshQuickAddComposer();
    }
}
