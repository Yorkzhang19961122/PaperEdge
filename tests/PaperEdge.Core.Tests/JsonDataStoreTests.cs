using PaperEdge.Core;
using Xunit;

namespace PaperEdge.Core.Tests;

public class JsonDataStoreTests
{
    private static readonly DateTimeOffset Day1 = TestTime.Now; // 2026-12-21 10:00 +08:00
    private static readonly DateTimeOffset Day2 = Day1.AddDays(1);

    private static AppData DataWithTask(string title, string projectName = "项目A")
    {
        var project = new Project { Id = "p-" + projectName, Name = projectName, Color = "#B56A4C", CreatedAt = Day1 };
        var task = new TodoItem
        {
            Id = "t-1",
            Title = title,
            Notes = "备注：中文与符号 <>& 都应原样保存",
            Priority = Priority.P1,
            DueDate = new DateOnly(2026, 12, 22),
            DueTime = new TimeOnly(18, 30),
            ReminderMinutesBefore = 10,
            NextReminderAt = new DateTimeOffset(2026, 12, 22, 18, 20, 0, Day1.Offset),
            ProjectId = project.Id,
            IsStarred = true,
            Subtasks = { new Subtask { Id = "s-1", Title = "第一项", IsDone = true } },
            IsCompleted = false,
            SortOrder = 10,
            CreatedAt = Day1,
            UpdatedAt = Day1,
        };
        return new AppData { Tasks = { task }, Projects = { project } };
    }

    private static JsonDataStore NewStore(TempDirectory temp, FakeClock clock) => new(temp.Path, clock.Get);

    [Fact]
    public void SaveAndLoad_RoundTrip_PreservesEverything()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        var data = DataWithTask("写周报");
        data.Settings.Theme = AppTheme.Dark;
        data.Settings.CapsuleSide = DockSide.Left;
        data.Settings.QuickAddHotkey = new HotkeySetting { Modifiers = 3, VirtualKey = 0x20 };

        store.Save(data);
        var result = store.Load();

        Assert.Null(result.RecoveredFrom);
        Assert.Null(result.CorruptCopyPath);
        Assert.False(result.StartedEmpty);
        var task = Assert.Single(result.Data.Tasks);
        Assert.Equal("写周报", task.Title);
        Assert.Equal("备注：中文与符号 <>& 都应原样保存", task.Notes);
        Assert.Equal(Priority.P1, task.Priority);
        Assert.Equal(new DateOnly(2026, 12, 22), task.DueDate);
        Assert.Equal(new TimeOnly(18, 30), task.DueTime);
        Assert.Equal(10, task.ReminderMinutesBefore);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 18, 20, 0, Day1.Offset), task.NextReminderAt);
        Assert.True(task.IsStarred);
        Assert.Equal("第一项", task.Subtasks.Single().Title);
        Assert.True(task.Subtasks.Single().IsDone);
        Assert.Equal(AppTheme.Dark, result.Data.Settings.Theme);
        Assert.Equal(DockSide.Left, result.Data.Settings.CapsuleSide);
        Assert.Equal(0x20, result.Data.Settings.QuickAddHotkey.VirtualKey);
        Assert.Equal("项目A", result.Data.Projects.Single().Name);

        var raw = File.ReadAllText(store.DataFilePath);
        Assert.Contains("写周报", raw); // readable UTF-8, not \u escapes
        Assert.Contains("\"schemaVersion\": 1", raw);
        Assert.Contains("\"priority\": \"p1\"", raw);
        Assert.False(File.Exists(store.DataFilePath + ".tmp"));
        Assert.True(File.Exists(Path.Combine(store.BackupsDirectory, "data-2026-12-21.json")));
    }

    [Fact]
    public void Save_CreatesPreviousVersionFile()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);

        store.Save(DataWithTask("第一版"));
        Assert.False(File.Exists(store.PreviousFilePath));
        store.Save(DataWithTask("第二版"));

        Assert.True(File.Exists(store.PreviousFilePath));
        var previous = JsonConfig.Deserialize<AppData>(File.ReadAllText(store.PreviousFilePath));
        Assert.Equal("第一版", previous!.Tasks.Single().Title);
        Assert.Equal("第二版", store.Load().Data.Tasks.Single().Title);
    }

    [Fact]
    public void Load_WhenPrimaryCorrupt_RecoversFromPreviousAndPreservesCorruptFile()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        store.Save(DataWithTask("第一版"));
        store.Save(DataWithTask("第二版"));
        File.WriteAllText(store.DataFilePath, "{ this is not valid json");

        var result = store.Load();

        Assert.False(result.StartedEmpty);
        Assert.Equal(store.PreviousFilePath, result.RecoveredFrom);
        Assert.Equal("第一版", result.Data.Tasks.Single().Title);
        Assert.NotNull(result.CorruptCopyPath);
        Assert.True(File.Exists(result.CorruptCopyPath));
        Assert.Contains("not valid json", File.ReadAllText(result.CorruptCopyPath!));
        Assert.False(File.Exists(store.DataFilePath));

        // Saving recovered data must not replace the previous-version backup with the corrupt file.
        store.Save(result.Data);
        var previous = JsonConfig.Deserialize<AppData>(File.ReadAllText(store.PreviousFilePath));
        Assert.Equal("第一版", previous!.Tasks.Single().Title);
        Assert.Equal("第一版", store.Load().Data.Tasks.Single().Title);
    }

    [Fact]
    public void Load_WhenPrimaryAndPreviousAreCorrupt_RecoversNewestDailyBackup()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        store.Save(DataWithTask("第一版 每日备份"));
        clock.Now = Day2;
        store.Save(DataWithTask("第二版 每日备份"));
        File.WriteAllText(store.DataFilePath, "broken primary");
        File.WriteAllText(store.PreviousFilePath, "broken previous");

        var result = store.Load();

        Assert.False(result.StartedEmpty);
        Assert.NotNull(result.RecoveredFrom);
        Assert.Equal(Path.Combine(store.BackupsDirectory, "data-2026-12-22.json"), result.RecoveredFrom);
        Assert.Equal("第二版 每日备份", result.Data.Tasks.Single().Title);
        Assert.NotNull(result.CorruptCopyPath);
        Assert.True(File.Exists(result.CorruptCopyPath));
    }

    [Fact]
    public void Load_WhenAllFilesAreCorrupt_StartsEmptyWithoutLosingCorruptCopy()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        store.Save(DataWithTask("第一版"));
        store.Save(DataWithTask("第二版"));
        File.WriteAllText(store.DataFilePath, "corrupt primary content");
        File.WriteAllText(store.PreviousFilePath, "corrupt previous content");
        Directory.Delete(store.BackupsDirectory, recursive: true);

        var result = store.Load();

        Assert.True(result.StartedEmpty);
        Assert.Null(result.RecoveredFrom);
        Assert.Empty(result.Data.Tasks);
        Assert.NotNull(result.CorruptCopyPath);
        Assert.Equal("corrupt primary content", File.ReadAllText(result.CorruptCopyPath!));
        Assert.False(File.Exists(store.DataFilePath));

        store.Save(result.Data);
        // The stale corrupt previous file is never promoted to data.json or overwritten with the corrupt primary.
        Assert.Equal("corrupt previous content", File.ReadAllText(store.PreviousFilePath));
        Assert.True(File.Exists(result.CorruptCopyPath!));
        var afterSave = store.Load();
        Assert.False(afterSave.StartedEmpty);
        Assert.Null(afterSave.RecoveredFrom);
        Assert.Empty(afterSave.Data.Tasks);
    }

    [Fact]
    public void Load_WhenPrimaryMissing_RecoversFromPrevious()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        store.Save(DataWithTask("第一版"));
        store.Save(DataWithTask("第二版"));
        File.Delete(store.DataFilePath);

        var result = store.Load();

        Assert.False(result.StartedEmpty);
        Assert.Equal(store.PreviousFilePath, result.RecoveredFrom);
        Assert.Equal("第一版", result.Data.Tasks.Single().Title);
        Assert.Null(result.CorruptCopyPath);
    }

    [Fact]
    public void Load_LegacySettings_DisablesFullScreenHidingOnce()
    {
        using var temp = new TempDirectory();
        var store = NewStore(temp, new FakeClock(Day1));
        // A v1.0.0 file: no settingsVersion and the old default hideOnFullscreen=true.
        File.WriteAllText(store.DataFilePath,
            "{\"schemaVersion\":1,\"tasks\":[],\"projects\":[],\"settings\":{\"hideOnFullscreen\":true,\"theme\":\"system\"}}");

        var first = store.Load();

        Assert.False(first.StartedEmpty);
        Assert.False(first.Data.Settings.HideOnFullscreen);
        Assert.Equal(AppSettings.CurrentSettingsVersion, first.Data.Settings.SettingsVersion);

        // Once migrated, the user's opt-in choice must survive the next load.
        first.Data.Settings.HideOnFullscreen = true;
        store.Save(first.Data, Day1);
        var second = store.Load();
        Assert.True(second.Data.Settings.HideOnFullscreen);
        Assert.Equal(AppSettings.CurrentSettingsVersion, second.Data.Settings.SettingsVersion);
    }

    [Fact]
    public void Load_FreshDirectory_StartsEmpty()
    {
        using var temp = new TempDirectory();
        var store = NewStore(temp, new FakeClock(Day1));

        var result = store.Load();

        Assert.True(result.StartedEmpty);
        Assert.Null(result.RecoveredFrom);
        Assert.Null(result.CorruptCopyPath);
        Assert.Empty(result.Data.Tasks);
        Assert.NotNull(result.Data.Settings);
        Assert.NotNull(result.Data.Settings.QuickAddHotkey);
    }

    [Fact]
    public void Load_FutureSchemaVersion_IsTreatedAsUnreadable()
    {
        using var temp = new TempDirectory();
        var store = NewStore(temp, new FakeClock(Day1));
        File.WriteAllText(store.DataFilePath, "{\"schemaVersion\": 99, \"tasks\": [], \"projects\": []}");

        var result = store.Load();

        Assert.True(result.StartedEmpty);
        Assert.NotNull(result.CorruptCopyPath);
        Assert.True(File.Exists(result.CorruptCopyPath));
    }

    [Fact]
    public void DailyBackups_KeepLatestFourteen()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);

        for (var i = 0; i < 20; i++)
        {
            clock.Now = Day1.AddDays(i);
            store.Save(DataWithTask($"第 {i} 天"));
        }

        var backups = Directory.EnumerateFiles(store.BackupsDirectory, "data-*.json")
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(JsonDataStore.BackupRetention, backups.Count);
        Assert.Equal("data-2026-12-27.json", backups.First());
        Assert.Equal("data-2027-01-09.json", backups.Last());
        Assert.DoesNotContain("data-2026-12-21.json", backups);
    }

    [Fact]
    public void EnsureDailyBackup_DoesNotOverwriteExistingSnapshot()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        store.Save(DataWithTask("保存时的版本"));

        var changed = DataWithTask("未保存的新版本");
        store.EnsureDailyBackup(changed, Day1);

        var snapshotPath = Path.Combine(store.BackupsDirectory, "data-2026-12-21.json");
        var snapshot = JsonConfig.Deserialize<AppData>(File.ReadAllText(snapshotPath));
        Assert.Equal("保存时的版本", snapshot!.Tasks.Single().Title);
    }

    [Fact]
    public void CreateManualBackup_WritesTimestampedSnapshot()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        var data = DataWithTask("手动备份内容");
        store.Save(data);

        var path = store.CreateManualBackup(data, Day1);

        Assert.True(File.Exists(path));
        Assert.Equal("manual-20261221-100000.json", Path.GetFileName(path));
        var snapshot = JsonConfig.Deserialize<AppData>(File.ReadAllText(path));
        Assert.Equal("手动备份内容", snapshot!.Tasks.Single().Title);
    }

    [Fact]
    public void Save_OverwritesPreviousDailyBackupOnlyOncePerDay()
    {
        using var temp = new TempDirectory();
        var clock = new FakeClock(Day1);
        var store = NewStore(temp, clock);
        store.Save(DataWithTask("当天第一次"));
        store.Save(DataWithTask("当天第二次"));

        var snapshot = JsonConfig.Deserialize<AppData>(File.ReadAllText(Path.Combine(store.BackupsDirectory, "data-2026-12-21.json")));
        Assert.Equal("当天第一次", snapshot!.Tasks.Single().Title);
    }
}
