using PaperEdge.Core;

namespace PaperEdge.Core.Tests;

internal static class TestTime
{
    /// <summary>Monday, 2026-12-21 10:00:00 +08:00.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.FromHours(8));

    public static TodoItem Task(
        string title,
        Priority priority = Priority.None,
        DateOnly? dueDate = null,
        TimeOnly? dueTime = null,
        bool starred = false,
        bool completed = false,
        string? projectId = null,
        double sortOrder = 0,
        DateTimeOffset? completedAt = null,
        DateTimeOffset? createdAt = null)
    {
        return new TodoItem
        {
            Id = Ids.NewId(),
            Title = title,
            Priority = priority,
            DueDate = dueDate,
            DueTime = dueTime,
            IsStarred = starred,
            IsCompleted = completed,
            ProjectId = projectId,
            SortOrder = sortOrder,
            CompletedAt = completedAt,
            CreatedAt = createdAt ?? Now,
            UpdatedAt = createdAt ?? Now,
        };
    }
}

internal sealed class FakeClock
{
    public FakeClock(DateTimeOffset now) => Now = now;
    public DateTimeOffset Now { get; set; }
    public DateTimeOffset Get() => Now;
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "paperedge-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
