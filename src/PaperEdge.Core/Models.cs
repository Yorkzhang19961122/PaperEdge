using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaperEdge.Core;

public enum Priority
{
    P0 = 0,
    P1 = 1,
    P2 = 2,
    P3 = 3,
    None = 4,
}

public enum SortMode
{
    Smart = 0,
    Manual = 1,
}

public enum TaskGroup
{
    Overdue = 0,
    Today = 1,
    Starred = 2,
    Unscheduled = 3,
    Tomorrow = 4,
    ThisWeek = 5,
    Later = 6,
}

public enum DockSide
{
    Right = 0,
    Left = 1,
}

public enum AppTheme
{
    System = 0,
    Light = 1,
    Dark = 2,
}

public sealed class Subtask
{
    public string Id { get; set; } = Ids.NewId();
    public string Title { get; set; } = "";
    public bool IsDone { get; set; }

    public Subtask Clone() => new() { Id = Id, Title = Title, IsDone = IsDone };
}

public sealed class TodoItem
{
    public string Id { get; set; } = Ids.NewId();
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool IsStarred { get; set; }
    public Priority Priority { get; set; } = Priority.None;
    public DateOnly? DueDate { get; set; }
    public TimeOnly? DueTime { get; set; }

    /// <summary>Minutes before the due moment. Null disables the reminder; 0 means "at due time".</summary>
    public int? ReminderMinutesBefore { get; set; }

    /// <summary>The next absolute moment at which a reminder should fire. Persisted so missed reminders survive restarts.</summary>
    public DateTimeOffset? NextReminderAt { get; set; }

    public string? ProjectId { get; set; }
    public List<Subtask> Subtasks { get; set; } = new();
    public bool IsCompleted { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public double SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public TodoItem Clone()
    {
        return new TodoItem
        {
            Id = Id,
            Title = Title,
            Notes = Notes,
            IsStarred = IsStarred,
            Priority = Priority,
            DueDate = DueDate,
            DueTime = DueTime,
            ReminderMinutesBefore = ReminderMinutesBefore,
            NextReminderAt = NextReminderAt,
            ProjectId = ProjectId,
            Subtasks = Subtasks.Select(s => s.Clone()).ToList(),
            IsCompleted = IsCompleted,
            CompletedAt = CompletedAt,
            SortOrder = SortOrder,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
        };
    }
}

public sealed class Project
{
    public string Id { get; set; } = Ids.NewId();
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#B56A4C";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class HotkeySetting
{
    /// <summary>Win32 MOD_* flags: Alt=1, Control=2, Shift=4, Win=8.</summary>
    public int Modifiers { get; set; } = 3;

    /// <summary>Win32 virtual key. 0x20 is Space.</summary>
    public int VirtualKey { get; set; } = 0x20;

    public HotkeySetting Clone() => new() { Modifiers = Modifiers, VirtualKey = VirtualKey };
}

public sealed class AppSettings
{
    public const int CurrentSettingsVersion = 2;

    /// <summary>Bumped when a setting default changes in a way that needs a one-time migration.</summary>
    public int SettingsVersion { get; set; } = CurrentSettingsVersion;

    public DockSide CapsuleSide { get; set; } = DockSide.Right;

    /// <summary>WinForms Screen.DeviceName (e.g. \\.\DISPLAY1), or null for the primary screen.</summary>
    public string? CapsuleScreen { get; set; }

    /// <summary>Vertical center of the capsule as a ratio (0..1) of the monitor's work area.</summary>
    public double CapsuleAnchorRatio { get; set; } = 0.42;

    public bool AlwaysOnTop { get; set; } = true;

    /// <summary>
    /// Off by default since 1.0.1: a full-screen-looking host/VDI overlay could otherwise hide the
    /// capsule immediately after launch. Can be enabled in Settings for game/video/presentation use.
    /// </summary>
    public bool HideOnFullscreen { get; set; }
    public bool AutoCollapsePanel { get; set; } = true;
    public bool HoverPreview { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool RemindersEnabled { get; set; } = true;
    public bool ReminderSound { get; set; } = true;
    public SortMode SortMode { get; set; } = SortMode.Smart;
    public AppTheme Theme { get; set; } = AppTheme.System;
    public HotkeySetting QuickAddHotkey { get; set; } = new();
    public bool UpcomingCollapsed { get; set; } = true;
    public bool HasCompletedFirstRun { get; set; }
}

public sealed class AppData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<TodoItem> Tasks { get; set; } = new();
    public List<Project> Projects { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
}

/// <summary>A task being created or edited. Used by the store to apply validation and scheduling rules.</summary>
public sealed class TaskDraft
{
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public Priority Priority { get; set; } = Priority.None;
    public DateOnly? DueDate { get; set; }
    public TimeOnly? DueTime { get; set; }
    public int? ReminderMinutesBefore { get; set; }
    public string? ProjectId { get; set; }
    public string? ProjectName { get; set; }
    public bool IsStarred { get; set; }
    public List<Subtask> Subtasks { get; set; } = new();
}

public static class Ids
{
    public static string NewId() => Guid.NewGuid().ToString("N");
}

/// <summary>Shared JSON configuration: camelCase, indented, readable Chinese, string enums.</summary>
public static class JsonConfig
{
    public static readonly JsonSerializerOptions Options = CreateOptions(indented: true);

    public static JsonSerializerOptions CreateOptions(bool indented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            WriteIndented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    public static string Serialize<T>(T value, bool indented = true)
    {
        return JsonSerializer.Serialize(value, indented ? Options : CreateOptions(indented: false));
    }

    public static T? Deserialize<T>(string json)
    {
        return JsonSerializer.Deserialize<T>(json, Options);
    }
}
