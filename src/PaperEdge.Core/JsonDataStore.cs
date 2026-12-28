using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PaperEdge.Core;

public sealed record LoadResult(
    AppData Data,
    string? RecoveredFrom,
    string? CorruptCopyPath,
    bool StartedEmpty);

/// <summary>
/// JSON persistence with atomic replacement, a previous-version file, daily backups and
/// corruption recovery. One app instance owns the directory at a time.
/// </summary>
public sealed partial class JsonDataStore
{
    public const int BackupRetention = 14;

    private readonly Func<DateTimeOffset> _clock;
    private bool _skipPreviousFileBackupOnNextSave;

    [GeneratedRegex(@"^data-\d{4}-\d{2}-\d{2}\.json$", RegexOptions.Compiled)]
    private static partial Regex DailyBackupNameRegex();

    public JsonDataStore(string dataDirectory, Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory)) throw new ArgumentException("数据目录不能为空。", nameof(dataDirectory));
        DataDirectory = Path.GetFullPath(dataDirectory);
        DataFilePath = Path.Combine(DataDirectory, "data.json");
        PreviousFilePath = Path.Combine(DataDirectory, "data.bak.json");
        BackupsDirectory = Path.Combine(DataDirectory, "backups");
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string DataDirectory { get; }
    public string DataFilePath { get; }
    public string PreviousFilePath { get; }
    public string BackupsDirectory { get; }

    public LoadResult Load()
    {
        Directory.CreateDirectory(DataDirectory);

        string? corruptCopyPath = null;
        if (File.Exists(DataFilePath))
        {
            if (TryRead(DataFilePath, out var primary, out _))
            {
                return new LoadResult(primary!, null, null, false);
            }

            // Preserve the bad primary before any later save can replace data.bak.json with it.
            corruptCopyPath = MoveCorruptPrimaryAside();
            if (corruptCopyPath is null) _skipPreviousFileBackupOnNextSave = true;
        }

        var backupCandidates = GetBackupCandidates();
        foreach (var candidate in backupCandidates)
        {
            if (TryRead(candidate, out var recovered, out _))
            {
                return new LoadResult(recovered!, candidate, corruptCopyPath, false);
            }
        }

        var fresh = new AppData();
        return new LoadResult(fresh, null, corruptCopyPath, true);
    }

    public void Save(AppData data, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Directory.CreateDirectory(DataDirectory);

        var json = JsonConfig.Serialize(data);
        var tempPath = DataFilePath + ".tmp";
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(DataFilePath) && !_skipPreviousFileBackupOnNextSave)
            {
                try
                {
                    File.Replace(tempPath, DataFilePath, PreviousFilePath, ignoreMetadataErrors: true);
                }
                catch (IOException)
                {
                    // Some file systems / filter drivers reject Replace; fall back to copy + move.
                    File.Copy(DataFilePath, PreviousFilePath, overwrite: true);
                    File.Move(tempPath, DataFilePath, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, DataFilePath, overwrite: true);
            }

            _skipPreviousFileBackupOnNextSave = false;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (IOException)
            {
                // Leaving a stale temp file is harmless; the next save overwrites it.
            }
        }

        TryCreateDailyBackup(data, now ?? _clock(), json);
    }

    /// <summary>Creates today's snapshot if it does not exist yet.</summary>
    public void EnsureDailyBackup(AppData data, DateTimeOffset? now = null)
    {
        TryCreateDailyBackup(data, now ?? _clock(), null);
    }

    /// <summary>Writes a timestamped manual snapshot and returns its path. Keeps the latest 14 manual snapshots.</summary>
    public string CreateManualBackup(AppData data, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Directory.CreateDirectory(BackupsDirectory);
        var stamp = (now ?? _clock()).DateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(BackupsDirectory, $"manual-{stamp}.json");
        var counter = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(BackupsDirectory, $"manual-{stamp}-{counter++}.json");
        }

        var json = JsonConfig.Serialize(data);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);

        var manual = Directory.EnumerateFiles(BackupsDirectory, "manual-*.json")
            .OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal)
            .ToList();
        foreach (var stale in manual.Skip(BackupRetention))
        {
            try { File.Delete(stale); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        return path;
    }

    private void TryCreateDailyBackup(AppData data, DateTimeOffset now, string? serializedJson)
    {
        try
        {
            Directory.CreateDirectory(BackupsDirectory);
            var dateText = now.DateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var backupPath = Path.Combine(BackupsDirectory, $"data-{dateText}.json");
            if (!File.Exists(backupPath))
            {
                var json = serializedJson ?? JsonConfig.Serialize(data);
                var temp = backupPath + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, backupPath, overwrite: true);
            }

            PruneDailyBackups();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A failed daily snapshot must not fail the primary save.
        }
    }

    private void PruneDailyBackups()
    {
        if (!Directory.Exists(BackupsDirectory)) return;
        var backups = Directory
            .EnumerateFiles(BackupsDirectory, "data-*.json")
            .Where(path => DailyBackupNameRegex().IsMatch(Path.GetFileName(path)))
            .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToList();

        foreach (var stale in backups.Skip(BackupRetention))
        {
            try
            {
                File.Delete(stale);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort pruning.
            }
        }
    }

    private List<string> GetBackupCandidates()
    {
        var candidates = new List<string>();
        if (File.Exists(PreviousFilePath)) candidates.Add(PreviousFilePath);

        if (Directory.Exists(BackupsDirectory))
        {
            candidates.AddRange(Directory
                .EnumerateFiles(BackupsDirectory, "data-*.json")
                .Where(path => DailyBackupNameRegex().IsMatch(Path.GetFileName(path)))
                .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal));
        }

        return candidates;
    }

    private string? MoveCorruptPrimaryAside()
    {
        var stamp = _clock().DateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var target = Path.Combine(DataDirectory, $"data.corrupt-{stamp}.json");
        var counter = 1;
        while (File.Exists(target))
        {
            target = Path.Combine(DataDirectory, $"data.corrupt-{stamp}-{counter++}.json");
        }

        try
        {
            File.Move(DataFilePath, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryRead(string path, out AppData? data, out string? error)
    {
        data = null;
        error = null;
        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json)) throw new JsonException("文件为空");

            // Detect files written before settingsVersion existed (v1.0.0 and earlier) for a one-time
            // migration of the old "hide on full screen" default. A missing settingsVersion is not
            // visible after deserialization because the property initializer fills in the current
            // value, so inspect the document first.
            var legacySettings = true;
            using (var document = JsonDocument.Parse(json))
            {
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyIgnoreCase(document.RootElement, "settings", out var settingsElement) &&
                    settingsElement.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyIgnoreCase(settingsElement, "settingsVersion", out _))
                {
                    legacySettings = false;
                }
            }

            var parsed = JsonSerializer.Deserialize<AppData>(json, JsonConfig.Options);
            if (parsed is null) throw new JsonException("文件内容为空");
            if (parsed.SchemaVersion > AppData.CurrentSchemaVersion)
            {
                throw new JsonException($"数据版本 {parsed.SchemaVersion} 高于当前支持的版本 {AppData.CurrentSchemaVersion}");
            }

            parsed.Tasks = parsed.Tasks?.Where(t => t is not null).ToList() ?? new List<TodoItem>();
            parsed.Projects = parsed.Projects?.Where(p => p is not null).ToList() ?? new List<Project>();
            parsed.Settings ??= new AppSettings();
            parsed.Settings.QuickAddHotkey ??= new HotkeySetting();
            if (legacySettings || parsed.Settings.SettingsVersion < AppSettings.CurrentSettingsVersion)
            {
                // v1.0.1: full-screen hiding is opt-in. Old files (including a v1.0.0 default of true)
                // get disabled once so a full-screen host shell cannot make the app appear missing.
                parsed.Settings.HideOnFullscreen = false;
                parsed.Settings.SettingsVersion = AppSettings.CurrentSettingsVersion;
            }
            if (parsed.SchemaVersion <= 0) parsed.SchemaVersion = AppData.CurrentSchemaVersion;
            data = parsed;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }
}
